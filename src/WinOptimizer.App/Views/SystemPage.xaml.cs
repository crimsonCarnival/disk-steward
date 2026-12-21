using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using WinOptimizer.App.ViewModels;

namespace WinOptimizer.App.Views;

public partial class SystemPage : UserControl
{
    private bool _loaded;

    public SystemPage() => InitializeComponent();

    private SystemViewModel Model => (SystemViewModel)DataContext;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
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

    private void OnOpenSettings(object sender, RoutedEventArgs e) => Shell.Settings(((SystemSettingRow)((Button)sender).DataContext).Page);

    private void OnSystemRestore(object sender, RoutedEventArgs e) =>
        Open(Path.Combine(Environment.SystemDirectory, "rstrui.exe"));

    private async void OnOpenFeatures(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            if (!await RestorePrompt.AllowAsync(Window.GetWindow(this))) return;
            using var window = Open(Path.Combine(Environment.SystemDirectory, "OptionalFeatures.exe"));
            if (window is null) return;
            await window.WaitForExitAsync();
            await Model.FeaturesClosedAsync();
        }
        finally
        {
            button.IsEnabled = true;
        }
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
