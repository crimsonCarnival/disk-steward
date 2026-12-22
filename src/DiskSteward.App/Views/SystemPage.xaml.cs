using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DiskSteward.App.ViewModels;

namespace DiskSteward.App.Views;

public partial class SystemPage : UserControl
{
    private bool _loaded;
    private bool _confirmingFeature;

    public SystemPage()
    {
        InitializeComponent();
        RowMenu.On<FeatureRow>(FeatureList, feature =>
        [
            new(Model.IsElevated ? Loc.T(feature.Enabled ? "system.features.turnOff" : "system.features.turnOn") : Model.FeatureAction,
                async () => await ChangeAsync(feature), Model.FeatureIdle),
            new(Loc.T("system.features.copyName"), () => RowMenu.Copy(feature.Id)),
        ]);
    }

    private SystemViewModel Model => (SystemViewModel)DataContext;

    internal Task RefreshPageAsync() => Tabs.SelectedIndex == 1 && !Model.FeatureIdle ? Task.CompletedTask :
        Tabs.SelectedIndex == 1 ? Model.LoadFeaturesAsync() : Model.LoadAsync();

    // Not Loaded: WPF raises that at startup for the pages of every tab, shown or not.
    private async void OnShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || _loaded) return;
        _loaded = true;
        await Model.LoadAsync();
    }

    private async void OnTab(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == sender && Tabs.SelectedIndex == 1 && Model.Features.Count == 0) await Model.LoadFeaturesAsync();
    }

    private async void OnChoose(object? sender, EventArgs e)
    {
        var box = (ComboBox)sender!;
        if (box.DataContext is SystemSettingRow row && box.SelectedValue is string value && value != row.Info.Value)
            await Model.ChangeAsync(row, value);
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is SystemSettingRow row) Shell.Settings(row.Page);
    }

    private void OnSystemRestore(object sender, RoutedEventArgs e) =>
        Open(Path.Combine(Environment.SystemDirectory, "rstrui.exe"));

    private async void OnOpenFeatures(object sender, RoutedEventArgs e) => await ChangeAsync(FeatureList.SelectedItem as FeatureRow);

    private async Task ChangeAsync(FeatureRow? row)
    {
        if (!Model.IsElevated)
        {
            if (Window.GetWindow(this) is MainWindow window) window.RequestElevation();
            return;
        }
        if (!Model.FeatureIdle || _confirmingFeature) return;
        if (row is null)
        {
            Model.Say("system.features.select");
            return;
        }
        var owner = Window.GetWindow(this);
        if (!ConfirmDialog.Ask(owner, Loc.T("system.features.toggle"),
                Loc.F("system.features.confirm", row.Name, Loc.T(row.Enabled ? "value.off" : "value.on")))) return;
        _confirmingFeature = true;
        try
        {
            if (await RestorePrompt.AllowAsync(owner)) await Model.ChangeFeatureAsync(row);
        }
        finally { _confirmingFeature = false; }
    }

    private Process? Open(string target)
    {
        try
        {
            return Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Model.Say("system.failed", e.Message);
            return null;
        }
    }
}
