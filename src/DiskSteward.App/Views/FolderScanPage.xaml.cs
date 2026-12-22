using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.App.Views;

public partial class FolderScanPage : UserControl
{
    public static readonly DependencyProperty OriginProperty =
        DependencyProperty.Register(nameof(Origin), typeof(TabItem), typeof(FolderScanPage));

    /// <summary>The page that opened this one, offered as a way back. Null when the user came here directly.</summary>
    public TabItem? Origin
    {
        get => (TabItem?)GetValue(OriginProperty);
        set => SetValue(OriginProperty, value);
    }

    public FolderScanPage()
    {
        InitializeComponent();
        RowMenu.On<ScanRow>(List, Menu);
        RowMenu.On<ScanRow>(Map, Menu);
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

    private void OnUp(object sender, RoutedEventArgs e) => Model.Up();

    // A click can reach a button WPF has just removed (opening a crumb rebuilds the trail), whose DataContext is then
    // a placeholder rather than a row. Such clicks are ignored here and in the other row handlers.
    private void OnCrumb(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is FolderNode folder) Model.Open(folder);
    }

    private void OnReveal(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is ScanRow row) Shell.Reveal(row.Path);
        else if (Model.Crumbs.LastOrDefault() is { } folder) Shell.Open(folder.Path);
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e) => OpenSelected();

    private void OnSelected(object sender, SelectionChangedEventArgs e) => Model.Pick(List.SelectedItems.Cast<ScanRow>().ToList());

    private void OnInsight(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is InsightRow row) Model.Filter(row.Insight);
    }

    private void OnShowAll(object sender, RoutedEventArgs e) => Model.Filter(null);

    private async void OnFindDuplicates(object sender, RoutedEventArgs e) => await Model.FindDuplicatesAsync();

    private async void OnReview(object sender, RoutedEventArgs e) => await ReviewAsync();

    /// <summary>Nothing is removed here: the review window asks, and its executor checks every item again.</summary>
    private async Task ReviewAsync()
    {
        if (Window.GetWindow(this) is not MainWindow window || await Model.PrepareAsync() is not { } candidates) return;
        await window.ReviewAsync(candidates);
        await Model.AfterReviewAsync(candidates);
    }

    private async void OnListKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OpenSelected();
        else if (e.Key == Key.Back) Model.Up();
        else if (e.Key != Key.Delete) return;
        e.Handled = true;
        if (e.Key == Key.Delete) await ReviewAsync();
    }

    private void OpenSelected()
    {
        if (List.SelectedItem is ScanRow { Entry.Folder: { } folder }) Model.Open(folder);
    }

    private IEnumerable<MenuEntry?> Menu(ScanRow row)
    {
        // A tile is not part of the list's selection yet. A row inside a larger selection keeps it, as in Explorer.
        if (!List.SelectedItems.Contains(row))
        {
            List.SelectedItem = row;
            List.ScrollIntoView(row);
        }
        if (row.Entry.Folder is { } folder) yield return new(Loc.T("scan.open"), () => Model.Open(folder));
        else
        {
            var type = FolderInsights.TypeOf(row.Name);
            yield return new(Loc.F("scan.type.only", type.Length == 0 ? Loc.T("scan.type.none") : type),
                async () => await Model.ShowTypeAsync(row));
        }
        yield return null;
        foreach (var entry in RowMenu.Paths(row.Path)) yield return entry;
        if (!row.Entry.IsFolder)
        {
            var address = DiskAddress.Of(row.Path);
            yield return new(Loc.T("scan.position.copy"),
                () => RowMenu.Copy(FolderScanViewModel.Describe(address!, row.Path)), address is not null);
        }
        yield return null;
        var count = List.SelectedItems.Count;
        yield return new(count == 1 ? Loc.T("scan.review") : Loc.F("scan.review.count", count.ToString("N0", Loc.Instance.Culture)),
                async () => await ReviewAsync(), Model.CanReview);
    }

    private void OnMapResized(object sender, SizeChangedEventArgs e) => Draw();

    private void Draw()
    {
        Map.Children.Clear();
        if (DataContext is not FolderScanViewModel model) return;

        var rows = model.Rows.Where(r => r.Entry.Bytes > 0).ToList();
        var shown = rows.Skip(model.MapStart).Take(FolderScanViewModel.MaxTiles).ToList();
        var smaller = rows.Skip(model.MapStart + FolderScanViewModel.MaxTiles).ToList();
        var rest = smaller.Sum(r => r.Entry.Bytes);
        var values = shown.Select(r => (double)r.Entry.Bytes).ToList();
        // The remainder goes in at its sorted position so the layout stays squarish.
        var restAt = rest == 0 ? -1 : values.FindIndex(v => v < rest) is var at and >= 0 ? at : values.Count;
        if (restAt >= 0) values.Insert(restAt, rest);

        var tiles = Treemap.Layout(values, Map.ActualWidth, Map.ActualHeight);
        var next = 0;
        for (var i = 0; i < tiles.Count; i++)
        {
            var row = i == restAt ? null : shown[next++];
            Add(tiles[i], row, row?.Name ?? Loc.F("scan.rest", smaller.Count.ToString("N0", Loc.Instance.Culture)), row?.Size ?? Loc.Size(rest));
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
            else Model.ShowSmaller();
        };
        if (row is not null) button.DataContext = row; // For its menu.
        Canvas.SetLeft(button, tile.X);
        Canvas.SetTop(button, tile.Y);
        Map.Children.Add(button);
    }
}
