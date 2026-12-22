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
        // Sampling runs only while the process list is on screen.
        _timer.Tick += async (_, _) =>
        {
            if (IsVisible && Tabs.SelectedIndex == 0 && Window.GetWindow(this)?.WindowState != WindowState.Minimized)
                await Model.SampleAsync();
        };
    }

    private TasksViewModel Model => (TasksViewModel)DataContext;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _timer.Start();
        await Model.SampleAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => _timer.Stop();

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
        if (ProcessList.SelectedItem is ProcessRow row
            && ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("tasks.end"), Loc.F("tasks.end.warning", row.Name, row.Id)))
            await Model.EndAsync(row);
    }

    // One selection across both lists, so the button acts on what the user picked last.
    private void OnPick(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0) return;
        (sender == StartupList ? SignInList : StartupList).SelectedItem = null;
    }

    // No restore point: this app keeps its own copy of every entry it turns off and undoes it from History (REC-02).
    private async void OnToggleStartup(object sender, RoutedEventArgs e)
    {
        if (SignInList.SelectedItem is ScheduledRow task)
        {
            if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("tasks.toggle"), Loc.F("tasks.toggle.warning", task.Name, task.State)))
                await Model.ToggleAsync(task);
            return;
        }
        if (StartupList.SelectedItem is not StartupRow row) return;
        var warning = row.Entry.State == StartupState.ReAdded
            ? Loc.F("tasks.startup.discard.warning", row.Name)
            : Loc.F("tasks.toggle.warning", row.Name, row.State);
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("tasks.toggle"), warning)) Model.Toggle(row);
    }

    private void OnOpenStartupApps(object sender, RoutedEventArgs e) => Shell.Settings(TasksViewModel.StartupAppsPage);

    private void OnRestartElevated(object sender, RoutedEventArgs e) => Elevation.Request(this);

    private async void OnToggleScheduled(object sender, RoutedEventArgs e)
    {
        if (ScheduledList.SelectedItem is ScheduledRow row
            && ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("tasks.toggle"), Loc.F("tasks.toggle.warning", row.Name, row.State)))
            await Model.ToggleAsync(row);
    }
}
