using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WinOptimizer.App.ViewModels;
using WinOptimizer.Core;

namespace WinOptimizer.App.Views;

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
        if (Tabs.SelectedIndex == 1) Model.LoadStartup();
        else if (Tabs.SelectedIndex == 2) await Model.LoadScheduledAsync();
    }

    private async void OnEnd(object sender, RoutedEventArgs e)
    {
        if (ProcessList.SelectedItem is ProcessRow row
            && ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("tasks.end"), Loc.F("tasks.end.warning", row.Name, row.Id)))
            await Model.EndAsync(row);
    }

    private async void OnToggleStartup(object sender, RoutedEventArgs e)
    {
        if (StartupList.SelectedItem is StartupRow row
            && ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("tasks.toggle"), Loc.F("tasks.toggle.warning", row.Name, row.State)))
        {
            // Entries for every user call for a restore point before they are switched off.
            if (row.Entry is { State: StartupState.On, Source: StartupSource.MachineRun or StartupSource.MachineRun32 or StartupSource.CommonFolder }
                && !await RestorePrompt.AllowAsync()) return;
            Model.Toggle(row);
        }
    }

    private async void OnToggleScheduled(object sender, RoutedEventArgs e)
    {
        if (ScheduledList.SelectedItem is ScheduledRow row
            && ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("tasks.toggle"), Loc.F("tasks.toggle.warning", row.Name, row.State)))
            await Model.ToggleAsync(row);
    }
}
