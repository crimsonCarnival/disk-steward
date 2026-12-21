using System.ComponentModel;
using System.Windows;
using Microsoft.Win32;
using WinOptimizer.App.ViewModels;

namespace WinOptimizer.App.Views;

public partial class MoveWindow : Window
{
    private readonly MoveViewModel _model;

    public MoveWindow(MoveViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
    }

    private void OnChooseDestination(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(this) == true) _model.SetDestination(dialog.FolderName);
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true };
        if (dialog.ShowDialog(this) == true) _model.Add(dialog.FileNames);
    }

    private async void OnMove(object sender, RoutedEventArgs e) => await _model.MoveAsync();

    private void OnCancel(object sender, RoutedEventArgs e) => _model.Cancel();

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_model.IsRunning) return;
        _model.Cancel(); // Stay open until the current file is settled and shown.
        e.Cancel = true;
    }
}
