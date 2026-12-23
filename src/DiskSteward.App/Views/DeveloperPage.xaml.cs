using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
        RowMenu.On<DockerRow>(DockerList, DockerMenu);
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

    private IEnumerable<MenuEntry?> DockerMenu(DockerRow row)
    {
        if (row.IsContainer) yield return new(row.Switch.ActionText, async () => await ActAsync(row.Switch), Model.IsIdle);
        if (row.CanDelete)
        {
            yield return new(Loc.T("dev.docker.delete"), async () => await DeleteItemAsync(row), Model.IsIdle);
            yield return null;
        }
        yield return new(Loc.T("apps.copyName"), () => RowMenu.Copy(row.Name));
        yield return new(Loc.T("dev.docker.copyId"), () => RowMenu.Copy(row.Item.Id));
    }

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
    private async void OnShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible) return;
        Model.LoadDisks();
        await LoadTabAsync();
    }

    private async void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == Tabs) await LoadTabAsync(); // The lists inside raise this too.
    }

    /// <summary>What fills the open tab. Null once it was done, when its button does it again, and where a folder has to be chosen.</summary>
    private Func<Task>? ToLoad => !IsVisible ? null : Tabs.SelectedIndex switch
    {
        0 when !Model.CachesMeasured => Model.MeasureAsync,
        1 when !Model.ModulesTried => Model.FindModulesAsync,
        3 when !Model.DockerReady => Model.CheckDockerAsync,
        _ => null,
    };

    private bool _waitsToLoad;

    private async Task LoadTabAsync()
    {
        if (_waitsToLoad) return; // It looks at whichever tab is open when the wait ends.
        _waitsToLoad = true;
        // The page does one thing at a time, and searching for node_modules can take a while.
        while (ToLoad is not null && Model.IsBusy) await Task.Delay(250);
        _waitsToLoad = false;
        if (ToLoad is { } load) await load();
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

    private async void OnStartDocker(object sender, RoutedEventArgs e) => await Model.StartDockerAsync();

    private async void OnCheckDocker(object sender, RoutedEventArgs e) => await Model.CheckDockerAsync();

    private async void OnDeleteItem(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is DockerRow row) await DeleteItemAsync(row);
    }

    private async Task DeleteItemAsync(DockerRow row)
    {
        if (row.Blocked is { } why) Model.SayBlocked(why);
        else await ActAsync(row.Delete);
    }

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
            // Starting a container loses nothing, so it is not asked about.
            if (row.Source is not ContainerChange { Action: ContainerAction.Start }
                && !ConfirmDialog.Ask(Window.GetWindow(this), row.ActionText, warning)) return;
            // The Docker list is filled again afterwards, which would send a long one back to its top.
            var scroll = Scroller(DockerList);
            var offset = scroll?.VerticalOffset ?? 0;
            await Model.ClearAsync(row);
            DockerList.UpdateLayout();
            scroll?.ScrollToVerticalOffset(offset);
        }
    }

    private static ScrollViewer? Scroller(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? Scroller(child)) is { } found) return found;
        }
        return null;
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
