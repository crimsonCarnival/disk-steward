using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using DiskSteward.App.ViewModels;

namespace DiskSteward.App.Views;

public partial class GamesPage : UserControl
{
    public GamesPage()
    {
        InitializeComponent();
        RowMenu.On<ProfileRow>(ProfileList, profile =>
        [
            new(Loc.T("games.session.start"), () => Start(profile), !Model.InSession),
            null,
            .. RowMenu.Paths(profile.Profile.Executable),
            null,
            new(Loc.T("games.remove"), () => Remove(profile)),
        ]);
    }

    private GamesViewModel Model => (GamesViewModel)DataContext;

    // Not Loaded: WPF raises that at startup for the pages of every tab, shown or not.
    private async void OnShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) await Model.LoadAsync();
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "*.exe|*.exe" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Model.Executable = dialog.FileName;
    }

    private void OnAdd(object sender, RoutedEventArgs e) => Model.Add();

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is ProfileRow row) Remove(row);
    }

    // The choices in a profile are not kept anywhere else, and History cannot bring it back.
    private void Remove(ProfileRow row)
    {
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("games.remove"), Loc.F("games.remove.warning", row.Name), Loc.T("games.remove")))
            Model.Remove(row);
    }

    private void OnStart(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is ProfileRow row) Start(row);
    }

    private void Start(ProfileRow row)
    {
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("games.session.start"), Loc.F("games.session.warning", row.Name, row.Detail)))
            Model.Start(row);
    }

    private void OnEnd(object sender, RoutedEventArgs e) => Model.End();

    private void OnRunCapture(object sender, RoutedEventArgs e) => Model.RunCapture();

    private void OnImport(object sender, RoutedEventArgs e)
    {
        if (Game.SelectedItem is not ProfileRow game)
        {
            Model.ChooseGame();
            return;
        }
        var dialog = new OpenFileDialog { Filter = "CSV|*.csv", InitialDirectory = GamesViewModel.CaptureFolder };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Model.Import(dialog.FileName, game, Scenario.Text);
    }

    private void OnCompare(object sender, SelectionChangedEventArgs e) =>
        Model.Compare(Before.SelectedItems.Cast<CaptureRow>().ToList(), After.SelectedItems.Cast<CaptureRow>().ToList());

    private async void OnGameMode(object sender, RoutedEventArgs e) => await Model.ToggleGameModeAsync();
}
