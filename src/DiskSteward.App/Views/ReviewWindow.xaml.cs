using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.App.Views;

public partial class ReviewWindow : Window
{
    private readonly ReviewViewModel _model;
    private bool _closeRequested;

    public ReviewWindow(ReviewViewModel model, IReadOnlyList<Candidate> candidates)
    {
        InitializeComponent();
        DataContext = _model = model;
        // Thousands of files take a moment to inspect, so the window opens first and shows how far that is.
        Loaded += async (_, _) => await _model.LoadAsync(candidates);
        RowMenu.On<ReviewRow>(ItemList, row => RowMenu.Paths(row.Path));
    }

    /// <summary>The user asked to restart as administrator. The main window does that once this one is closed.</summary>
    public bool WantsElevation { get; private set; }

    private void OnElevate(object sender, RoutedEventArgs e)
    {
        WantsElevation = true;
        Close();
    }

    private void OnSelectAll(object sender, RoutedEventArgs e) => _model.SelectAll(true);

    private void OnSelectNone(object sender, RoutedEventArgs e) => _model.SelectAll(false);

    private async void OnRecycle(object sender, RoutedEventArgs e) => await ApplyAsync(ChangeKind.Recycle);

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        var selected = _model.Selected;
        if (selected.Count == 0) return;

        var warning = Loc.F("cleanup.delete.warning", selected.Count, Loc.Size(selected.Sum(r => r.Bytes)));
        var sample = string.Join("\n", selected.Take(8).Select(r => r.Path)) + (selected.Count > 8 ? "\n..." : "");
        if (ConfirmDialog.Ask(this, Loc.T("cleanup.delete.confirm"), $"{warning}\n\n{sample}"))
            await ApplyAsync(ChangeKind.PermanentDelete);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _model.Cancel();

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private async Task ApplyAsync(ChangeKind kind)
    {
        await _model.ApplyAsync(kind);
        if (_closeRequested) Close();
        else CloseButton.Focus();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _model.CancelLoading();
        if (!_model.IsRunning) return;
        _closeRequested = true;
        _model.Cancel();
        e.Cancel = true;
    }
}
