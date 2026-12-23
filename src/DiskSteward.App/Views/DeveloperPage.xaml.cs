using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.App.Views;

public partial class DeveloperPage : UserControl
{
    public DeveloperPage()
    {
        InitializeComponent();
        RowMenu.On<ActionRow>(CacheList, Menu);
        RowMenu.On<ActionRow>(DockerList, Menu);
        RowMenu.On<DockerRow>(DockerList, row => [new(Loc.T("apps.copyName"), () => RowMenu.Copy(row.Name)), new(Loc.T("dev.docker.copyId"), () => RowMenu.Copy(row.Item.Id))]);
        RowMenu.On<ProjectRow>(ProjectList, ProjectMenu);
        RowMenu.On<ProjectRow>(ModuleList, ProjectMenu);
        RowMenu.On<DiskRow>(DiskList, disk => RowMenu.Paths(disk.Path));
    }

    private IEnumerable<MenuEntry?> ProjectMenu(ProjectRow project) =>
        [
            new(Loc.T("app.menu.reviewFolder"), async () => await ReviewAsync([DeveloperViewModel.ToCandidate(project)]), Model.IsIdle),
            RowMenu.Tick(project.IsSelected, () => project.IsSelected = !project.IsSelected, Model.IsIdle),
            null,
            .. RowMenu.Paths(project.FullPath),
            new(Loc.T("dev.projects.copyCommand"), () => RowMenu.Copy(project.Folder.RebuildCommand)),
        ];

    private IEnumerable<MenuEntry?> Menu(ActionRow row)
    {
        yield return new(row.ActionText, async () => await ActAsync(row), row.CanAct && Model.IsIdle);
        if (row.Command.Length > 0 && !row.Copies) yield return new(Loc.T("dev.copy"), () => RowMenu.Copy(row.Command));
        // A tool can keep its cache in several folders; one entry could not say which it means.
        if (row.Folders.Length == 0 || row.Folders.Contains(Environment.NewLine)) yield break;
        yield return null;
        foreach (var entry in RowMenu.Paths(row.Folders)) yield return entry;
    }

    private DeveloperViewModel Model => (DeveloperViewModel)DataContext;

    // Not Loaded: WPF raises that at startup for the pages of every tab, shown or not.
    private void OnShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) Model.LoadDisks();
    }

    internal Task RefreshPageAsync() => Tabs.SelectedIndex switch
    {
        1 => Model.FindModulesAsync(),
        2 => Model.RefreshProjectsAsync(),
        3 => Model.CheckDockerAsync(),
        4 => RefreshDisksAsync(),
        _ => Model.MeasureAsync(),
    };

    private Task RefreshDisksAsync()
    {
        Model.LoadDisks();
        return Task.CompletedTask;
    }

    private void OnCloseElevated(object sender, RoutedEventArgs e) => Window.GetWindow(this)?.Close();

    private async void OnMeasure(object sender, RoutedEventArgs e) => await Model.MeasureAsync();

    private async void OnCheckDocker(object sender, RoutedEventArgs e) => await Model.CheckDockerAsync();

    private async void OnAction(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ActionRow row) await ActAsync(row);
    }

    private async Task ActAsync(ActionRow row)
    {
        if (row.Source is CacheFolder folder)
        {
            // A folder goes through the same preview as everything else.
            await ReviewAsync([DeveloperViewModel.ToCandidate(folder, row.Bytes)]);
        }
        else if (row.Copies)
        {
            Clipboard.SetText(row.Command);
            Model.Copied();
        }
        else
        {
            var warning = row.Source is DevCache ? Loc.F("dev.clear.warning", row.Command)
                : row.Source is Toolchain ? Loc.F("dev.toolchain.warning", row.Command)
                : $"{row.Note}\n\n{row.Command}";
            if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("dev.clear"), warning)) await Model.ClearAsync(row);
        }
    }

    private async void OnChooseProjects(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Model.FindProjectsAsync(dialog.FolderName);
    }

    private async void OnFindModules(object sender, RoutedEventArgs e) => await Model.FindModulesAsync();

    private void OnSelectModules(object sender, RoutedEventArgs e) => Model.SelectModules(true);

    private void OnSelectNoModules(object sender, RoutedEventArgs e) => Model.SelectModules(false);

    private async void OnRemoveModules(object sender, RoutedEventArgs e) => await ReviewAsync(Model.SelectedModules());

    private async void OnReviewProjects(object sender, RoutedEventArgs e)
    {
        await ReviewAsync(Model.SelectedProjects()); // With nothing ticked, the review says so.
    }

    private async Task ReviewAsync(IReadOnlyList<Candidate> candidates)
    {
        if (Window.GetWindow(this) is MainWindow window) await window.ReviewAsync(candidates);
    }
}
