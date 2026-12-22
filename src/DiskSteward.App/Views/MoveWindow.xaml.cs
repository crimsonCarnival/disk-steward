using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using DiskSteward.App.ViewModels;

namespace DiskSteward.App.Views;

public partial class MoveWindow : Window
{
    private readonly MoveViewModel _model;
    private bool _closeRequested;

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

    private async void OnMove(object sender, RoutedEventArgs e)
    {
        await _model.MoveAsync();
        if (_closeRequested) Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _model.Cancel();

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_model.IsRunning) return;
        _closeRequested = true;
        _model.Cancel();
        e.Cancel = true;
    }
}
