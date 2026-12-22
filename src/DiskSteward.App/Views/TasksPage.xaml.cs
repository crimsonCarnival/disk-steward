using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.App.Views;

public partial class TasksPage : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };

    public TasksPage()
    {
        InitializeComponent();
        AddMenus();
        // Sampling runs only while the process list is on screen.
        _timer.Tick += async (_, _) =>
        {
            if (IsVisible && Tabs.SelectedIndex == 0 && Window.GetWindow(this)?.WindowState != WindowState.Minimized)
                await Model.SampleAsync();
        };
    }

    private void AddMenus()
    {
        RowMenu.On<ProcessRow>(ProcessList, process =>
        [
            new(Loc.T("tasks.end"), async () => await EndAsync(process), process.CanEnd),
            null,
            new(Loc.F("tasks.filterPublisher", process.Company ?? Loc.T("tasks.unavailable")),
                () => Model.ShowPublisher(process.Company!), process.Company is { Length: > 0 } name && !name.Contains('"')),
            new(Loc.T("tasks.copyId"), () => RowMenu.Copy(process.Id)),
            .. process.Path.Length > 0 ? RowMenu.Paths(process.Path) : [],
        ]);
        RowMenu.On<StartupRow>(StartupList, entry =>
        [
            new(Loc.T("tasks.toggle"), () => Toggle(entry)),
            new(Loc.T("dev.copy"), () => RowMenu.Copy(entry.Command), entry.Command.Length > 0),
        ]);
        RowMenu.On<ScheduledRow>(SignInList, Menu);
        RowMenu.On<ScheduledRow>(ScheduledList, Menu);
    }

    private IEnumerable<MenuEntry?> Menu(ScheduledRow task) =>
    [
        new(Loc.T("tasks.toggle"), async () => await ToggleAsync(task), Model.IsIdle),
        new(Loc.T("dev.copy"), () => RowMenu.Copy(task.Command), task.Command.Length > 0),
    ];

    private TasksViewModel Model => (TasksViewModel)DataContext;

    // Not Loaded: WPF raises that at startup for the pages of every tab, shown or not.
    private async void OnShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        _timer.IsEnabled = IsVisible;
        if (IsVisible) await Model.SampleAsync();
    }

    private async void OnTab(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Tabs || DataContext is null) return;
        if (Tabs.SelectedIndex == 1)
        {
            Model.LoadStartup();
            await Task.WhenAll(Model.LoadScheduledAsync(), Model.LoadBootAsync());
        }
        else if (Tabs.SelectedIndex == 2) await Model.LoadScheduledAsync();
    }

    internal async Task RefreshPageAsync()
    {
        switch (Tabs.SelectedIndex)
        {
            case 1:
                Model.LoadStartup();
                await Task.WhenAll(Model.LoadScheduledAsync(), Model.LoadBootAsync());
                break;
            case 2: await Model.LoadScheduledAsync(); break;
            default: await Model.SampleAsync(); break;
        }
    }

    private async void OnEnd(object sender, RoutedEventArgs e)
    {
        if (ProcessList.SelectedItem is ProcessRow row) await EndAsync(row);
    }

    private async Task EndAsync(ProcessRow row)
    {
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("tasks.end"), Loc.F("tasks.end.warning", row.Name, row.Id)))
            await Model.EndAsync(row);
    }

    public static readonly DependencyProperty HasPickProperty =
        DependencyProperty.Register(nameof(HasPick), typeof(bool), typeof(TasksPage));

    /// <summary>Something is selected in either startup list.</summary>
    public bool HasPick { get => (bool)GetValue(HasPickProperty); private set => SetValue(HasPickProperty, value); }

    // One selection across both lists, so the button acts on what the user picked last.
    private void OnPick(object sender, SelectionChangedEventArgs e)
    {
        HasPick = StartupList.SelectedItem is not null || SignInList.SelectedItem is not null;
        if (e.AddedItems.Count == 0) return;
        (sender == StartupList ? SignInList : StartupList).SelectedItem = null;
    }

    // No restore point: this app keeps its own copy of every entry it turns off and undoes it from History (REC-02).
    private async void OnToggleStartup(object sender, RoutedEventArgs e)
    {
        if (SignInList.SelectedItem is ScheduledRow task) await ToggleAsync(task);
        else if (StartupList.SelectedItem is StartupRow row) Toggle(row);
    }

    private void Toggle(StartupRow row)
    {
        var warning = row.Entry.State == StartupState.ReAdded
            ? Loc.F("tasks.startup.discard.warning", row.Name)
            : Loc.F("tasks.toggle.warning", row.Name, row.State);
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("tasks.toggle"), warning)) Model.Toggle(row);
    }

    private void OnOpenStartupApps(object sender, RoutedEventArgs e) => Shell.Settings(TasksViewModel.StartupAppsPage);

    private void OnRestartElevated(object sender, RoutedEventArgs e) => Elevation.Request(this);

    private async void OnToggleScheduled(object sender, RoutedEventArgs e)
    {
        if (ScheduledList.SelectedItem is ScheduledRow row) await ToggleAsync(row);
    }

    private async Task ToggleAsync(ScheduledRow row)
    {
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("tasks.toggle"), Loc.F("tasks.toggle.warning", row.Name, row.State)))
            await Model.ToggleAsync(row);
    }
}
