using System.ComponentModel;
using System.Windows;
using WinOptimizer.App.ViewModels;
using WinOptimizer.Core;

namespace WinOptimizer.App.Views;

public partial class ReviewWindow : Window
{
    private readonly ReviewViewModel _model;

    public ReviewWindow(ReviewViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
    }

    private void OnSelectAll(object sender, RoutedEventArgs e) => _model.SelectAll(true);

    private void OnSelectNone(object sender, RoutedEventArgs e) => _model.SelectAll(false);

    private async void OnRecycle(object sender, RoutedEventArgs e) => await _model.ApplyAsync(ChangeKind.Recycle);

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        var selected = _model.Selected;
        if (selected.Count == 0) return;

        var warning = Loc.F("cleanup.delete.warning", selected.Count, Loc.Size(selected.Sum(r => r.Bytes)));
        var sample = string.Join("\n", selected.Take(8).Select(r => r.Path)) + (selected.Count > 8 ? "\n..." : "");
        if (ConfirmDialog.Ask(this, Loc.T("cleanup.delete.confirm"), $"{warning}\n\n{sample}"))
            await _model.ApplyAsync(ChangeKind.PermanentDelete);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _model.Cancel();

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_model.IsRunning) return;
        _model.Cancel(); // Stay open until the current item finishes and outcomes are shown.
        e.Cancel = true;
    }
}
