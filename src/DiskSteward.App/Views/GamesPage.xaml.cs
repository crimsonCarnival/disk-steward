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
        RowMenu.On<GameRow>(InstalledList, game =>
        [
            new(Loc.T("games.library.use"), () => Use(game), game.CanUse),
            new(Loc.T("games.uninstall"), async () => await UninstallAsync(game)),
            null,
            .. RowMenu.Paths(game.Path),
        ]);
        RowMenu.On<LeftoverRow>(LeftoverList, folder =>
        [
            new(Loc.T("app.menu.scan"), async () => await ScanAsync(folder.Path)),
            null,
            .. RowMenu.Paths(folder.Path),
        ]);
        RowMenu.On<ProfileRow>(ProfileList, profile =>
        [
            new(Loc.T("games.play"), () => Model.Play(profile), !Model.InSession),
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
        if (IsVisible) await Task.WhenAll(Model.LoadAsync(), Model.FindGamesAsync());
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "*.exe|*.exe" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Model.Choose(dialog.FileName);
    }

    private void OnUse(object sender, RoutedEventArgs e)
    {
        if (InstalledList.SelectedItem is GameRow row) Use(row);
    }

    private async void OnUninstall(object sender, RoutedEventArgs e)
    {
        if (InstalledList.SelectedItem is GameRow row) await UninstallAsync(row);
    }

    private async Task UninstallAsync(GameRow row)
    {
        var (by, app) = GamesViewModel.RemovalOf(row);
        switch (by)
        {
            case GameRemoval.Steam: Model.RemoveWithSteam(row); break;
            case GameRemoval.App: (Window.GetWindow(this) as MainWindow)?.ShowApp(app); break;
            case GameRemoval.Launcher: Model.SayUseLauncher(row); break;
            // No uninstaller at all: its files can be looked through and deleted.
            default: await ScanAsync(row.Path); break;
        }
    }

    private Task ScanAsync(string folder) =>
        Window.GetWindow(this) is MainWindow window ? window.OpenFolderScanAsync(folder) : Task.CompletedTask;

    private async void OnReviewLeftovers(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not MainWindow window) return;
        var (folders, guard) = await Model.LeftoversToReviewAsync();
        await window.ReviewAsync(folders, guard: guard);
        await Model.FindGamesAsync();
    }

    private void OnPlay(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is ProfileRow row) Model.Play(row);
    }

    private void OnGuided(object sender, RoutedEventArgs e) => Model.Guided.Next(Game.SelectedItem as ProfileRow, Scenario.Text);

    private void OnCancelGuided(object sender, RoutedEventArgs e) => Model.Guided.Cancel();

    private void Use(GameRow row)
    {
        Model.Use(row);
        ProfilesTab.IsSelected = true;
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

    private void OnCompare(object sender, SelectionChangedEventArgs e)
    {
        RemoveCaptures.IsEnabled = Before.SelectedItems.Count + After.SelectedItems.Count > 0;
        Model.Compare(Before.SelectedItems.Cast<CaptureRow>().ToList(), After.SelectedItems.Cast<CaptureRow>().ToList());
    }

    private void OnRemoveCaptures(object sender, RoutedEventArgs e)
    {
        // Both lists show the same captures, so one can be selected twice.
        var rows = Before.SelectedItems.Cast<CaptureRow>().Union(After.SelectedItems.Cast<CaptureRow>()).ToList();
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("games.capture.remove"), Loc.F("games.capture.remove.warning", rows.Count),
                Loc.T("games.capture.remove"))) Model.RemoveCaptures(rows);
    }

    private async void OnGameMode(object sender, RoutedEventArgs e) => await Model.ToggleGameModeAsync();
}
