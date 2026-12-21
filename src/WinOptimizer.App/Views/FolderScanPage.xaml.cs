using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using WinOptimizer.App.ViewModels;
using WinOptimizer.Core;

namespace WinOptimizer.App.Views;

public partial class FolderScanPage : UserControl
{
    private const int MaxTiles = 40;

    public FolderScanPage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is FolderScanViewModel old) old.Changed -= Draw;
            if (e.NewValue is FolderScanViewModel model) model.Changed += Draw;
        };
    }

    private FolderScanViewModel Model => (FolderScanViewModel)DataContext;

    private async void OnChoose(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Model.ScanAsync(dialog.FolderName);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = Dropped(e) is null ? DragDropEffects.None : DragDropEffects.Link;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (Dropped(e) is { } folder) await Model.ScanAsync(folder);
    }

    private static string? Dropped(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths && Directory.Exists(paths[0]) ? paths[0] : null;

    private void OnCancel(object sender, RoutedEventArgs e) => Model.Cancel();

    private void OnUp(object sender, RoutedEventArgs e) => Model.Up();

    private void OnCrumb(object sender, RoutedEventArgs e) => Model.Open((FolderNode)((FrameworkElement)sender).DataContext);

    private void OnReveal(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is ScanRow row) Shell.Reveal(row.Path);
        else if (Model.Crumbs.LastOrDefault() is { } folder) Shell.Open(folder.Path);
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e) => OpenSelected();

    private void OnSelected(object sender, SelectionChangedEventArgs e) => Model.Explain((List.SelectedItem as ScanRow)?.Path);

    private void OnListKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OpenSelected();
        else if (e.Key == Key.Back) Model.Up();
        else return;
        e.Handled = true;
    }

    private void OpenSelected()
    {
        if (List.SelectedItem is ScanRow { Entry.Folder: { } folder }) Model.Open(folder);
    }

    private void OnMapResized(object sender, SizeChangedEventArgs e) => Draw();

    private void Draw()
    {
        Map.Children.Clear();
        if (DataContext is not FolderScanViewModel model) return;

        var rows = model.Rows.Where(r => r.Entry.Bytes > 0).ToList();
        var shown = rows.Take(MaxTiles).ToList();
        var rest = rows.Skip(MaxTiles).Sum(r => r.Entry.Bytes);
        var values = shown.Select(r => (double)r.Entry.Bytes).ToList();
        // The remainder goes in at its sorted position so the layout stays squarish.
        var restAt = rest == 0 ? -1 : values.FindIndex(v => v < rest) is var at and >= 0 ? at : values.Count;
        if (restAt >= 0) values.Insert(restAt, rest);

        var tiles = Treemap.Layout(values, Map.ActualWidth, Map.ActualHeight);
        var next = 0;
        for (var i = 0; i < tiles.Count; i++)
        {
            var row = i == restAt ? null : shown[next++];
            Add(tiles[i], row, row?.Name ?? Loc.T("scan.rest"), row?.Size ?? Loc.Size(rest));
        }
    }

    private void Add(Tile tile, ScanRow? row, string name, string size)
    {
        var label = new StackPanel();
        if (tile.Width > 60 && tile.Height > 26)
            label.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (tile.Width > 60 && tile.Height > 46) label.Children.Add(new TextBlock { Text = size, FontSize = 12 });

        var area = row is null || row.AreaName.Length == 0 ? "" : $", {row.AreaName}";

        var button = new Button
        {
            Style = (Style)Resources["Tile"],
            Width = Math.Max(0, tile.Width - 2),
            Height = Math.Max(0, tile.Height - 2),
            Content = label,
            ToolTip = $"{name}\n{size}{area}",
            Background = (Brush)FindResource($"Brush.Area.{row?.Area ?? DriveArea.Other}"),
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{name}, {size}{area}");
        button.Click += (_, _) =>
        {
            if (row?.Entry.Folder is { } folder) Model.Open(folder);
            else if (row is not null) { List.SelectedItem = row; List.ScrollIntoView(row); }
        };
        Canvas.SetLeft(button, tile.X);
        Canvas.SetTop(button, tile.Y);
        Map.Children.Add(button);
    }
}
