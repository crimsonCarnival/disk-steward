using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using WinOptimizer.App.ViewModels;
using WinOptimizer.Core;

namespace WinOptimizer.App.Views;

public partial class StorageSensePage : UserControl
{
    public StorageSensePage() => InitializeComponent();

    private StorageSenseViewModel Model => (StorageSenseViewModel)DataContext;

    private void OnLoaded(object sender, RoutedEventArgs e) => Model.Reload();

    private void OnReread(object sender, RoutedEventArgs e) => Model.Reload();

    private void OnOpenSettings(object sender, RoutedEventArgs e) =>
        Shell.Settings(StorageSense.SettingsUri);
}
