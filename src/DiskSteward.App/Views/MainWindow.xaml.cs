using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.App.Views;

/// <summary>Only forwards clicks and opens dialogs. State and logic live in the view models.</summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _model;
    private bool _refreshingPage, _frontBusy;

    public MainWindow(MainViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
        AddMenus();
        // The Refresh button waits for the open page, and nothing else would make WPF ask about it again.
        _model.Activity.PropertyChanged += (_, _) =>
        {
            var busy = _model.Activity.Front is { IsBusy: true };
            if (busy == _frontBusy) return;
            _frontBusy = busy;
            CommandManager.InvalidateRequerySuggested();
        };
        Loaded += (_, _) => _model.RefreshOverview();
        IsVisibleChanged += (_, _) => WatchProcesses();
        StateChanged += (_, _) => WatchProcesses();
        _model.Monitor.Ticked += () => _model.IdleScans.Check(ScanOnScreen(), DateTime.UtcNow);
    }

    /// <summary>Listing every process is the costly part of monitoring, so it runs only while its figures can be seen.</summary>
    private void WatchProcesses() => _model.Monitor.ShowProcesses = IsVisible && WindowState != WindowState.Minimized
        && (Nav.SelectedIndex == 0 || Nav.SelectedItem == GamesTab);

    /// <summary>The page whose scan the user can see now. A minimized or hidden window shows none.</summary>
    private IScanHolder? ScanOnScreen() => !IsVisible || WindowState == WindowState.Minimized ? null : Nav.SelectedItem switch
    {
        var tab when tab == StorageTab || tab == AppsTab => _model, // Apps shows sizes the drive scan measured.
        var tab when tab == FolderTab => _model.FolderScan,
        var tab when tab == UnusedTab => _model.Unused,
        _ => null, // The dashboard keeps its own totals.
    };

    private void AddMenus()
    {
        RowMenu.On<DriveRow>(DriveList, drive =>
        [
            new(drive.ScanText, async () => await _model.MapDriveAsync(drive.Root), _model.IsIdle),
            new(Loc.T("app.menu.explorer"), () => Shell.Open(drive.Root)),
        ]);
        RowMenu.On<FolderRow>(FolderTree, folder => FolderMenu(folder.Path));
        RowMenu.On<ChangeRow>(ChangeList, change => FolderMenu(change.Path));
        RowMenu.On<FileRow>(LargeList, file =>
        [
            new(Loc.T("app.menu.reviewFile"), async () => await ReviewAsync([MainViewModel.LargeCandidate(file)]), _model.IsIdle),
            new(Loc.T("move.open"), () => OpenMove([file.Path]), _model.IsIdle),
            RowMenu.Tick(file.IsSelected, () => file.IsSelected = !file.IsSelected, _model.IsIdle),
            null,
            .. RowMenu.Paths(file.Path),
        ]);
        RowMenu.On<FileRow>(DuplicateList, file =>
        [
            new(Loc.T("storage.duplicates.keepThis"), () => MainViewModel.KeepOnly(file, _model.Duplicates), _model.IsIdle),
            RowMenu.Tick(file.IsSelected, () => file.IsSelected = !file.IsSelected, _model.IsIdle),
            null,
            .. RowMenu.Paths(file.Path),
        ]);
        RowMenu.On<RecommendationRow>(RecommendationList, group =>
        [
            new(Loc.T("app.menu.reviewGroup"), async () => await ReviewAsync(MainViewModel.CandidatesOf(group)), _model.IsIdle),
        ]);
        RowMenu.On<SkippedRow>(SkippedList, skipped => RowMenu.Paths(skipped.Path));
        RowMenu.On<HistoryRow>(HistoryList, HistoryMenu);
    }

    private IEnumerable<MenuEntry?> FolderMenu(string path) =>
    [
        new(Loc.T("app.menu.scan"), async () => await OpenFolderScanAsync(path), _model.FolderScan.IsIdle && Directory.Exists(path)),
        null,
        .. RowMenu.Paths(path),
    ];

    private IEnumerable<MenuEntry?> HistoryMenu(HistoryRow row) =>
    [
        new(Loc.T("history.undo.action"), async () => await UndoAsync(row), row.CanUndo && _model.History.IsIdle),
        new(Loc.T("history.undo.run"), async () => await _model.History.UndoAsync(row, wholeRun: true), row.CanUndo && _model.History.IsIdle),
        null,
        new(Loc.T("history.copy"), () => RowMenu.Copy(row.Details)),
        // Settings and maintenance runs have a name, not a path.
        .. row.Action.Kind is ChangeKind.Setting or ChangeKind.Maintenance ? [] : RowMenu.Paths(row.Path),
    ];

    private WidgetWindow? _widget;

    /// <summary>Restarts the app elevated on the given <see cref="TabPlace"/>; false when the UAC prompt was declined.</summary>
    internal Func<string, bool>? RestartAsAdministrator { get; init; }

    /// <summary>Asks first, because the restart drops scan results and open lists (QR-03).</summary>
    internal void RequestElevation()
    {
        if (RestartAsAdministrator is null || _model.IsElevated) return;
        if (_model.Activity.IsBusy || _model.Games.InSession)
        {
            _model.ShowMessage("elevation.busy");
            return;
        }
        if (!ConfirmDialog.Ask(this, Loc.T("elevation.restart"), Loc.T("elevation.restart.warning"), Loc.T("elevation.restart"))) return;
        if (!RestartAsAdministrator(TabPlace.Of(Nav))) _model.ShowMessage("elevation.declined");
    }

    /// <summary>Opens the page the app was restarted from, once the pages have their data to load from.</summary>
    internal void OpenPlace(string place) =>
        _ = Dispatcher.BeginInvoke(() => TabPlace.Open(Nav, place), System.Windows.Threading.DispatcherPriority.Loaded);

    private void OnRestartElevated(object sender, RoutedEventArgs e) => RequestElevation();

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        if (_model.Log is { HasEntries: true } log) Shell.Open(log.CurrentFile);
    }

    private void OnDismissCrash(object sender, RoutedEventArgs e) => _model.CrashedLastTime = false;

    /// <summary>Set when this process may show the widget: no other process is already showing it.</summary>
    internal bool OwnsWidget { get; set; }

    /// <summary>Shows or closes the widget to match the saved choice.</summary>
    internal void SyncWidget()
    {
        if (!OwnsWidget) return;
        if (_model.Monitor.WidgetOn && _widget is null)
        {
            _widget = new WidgetWindow(_model.Monitor, preview => _ = OpenFromWidgetAsync(preview));
            _widget.Show();
        }
        else if (!_model.Monitor.WidgetOn && _widget is not null)
        {
            _widget.Close();
            _widget = null;
            if (!IsVisible) Application.Current.Shutdown();
        }
    }

    internal async Task OpenFromWidgetAsync(bool preview)
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (preview && IsEnabled && !_model.IsBusy) await OptimizeAsync();
    }

    /// <summary>
    /// While the widget is showing, closing the window only hides it. During a game session the user may keep
    /// the app watching, hidden, so the profile is put back when the game exits rather than at the next start.
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_widget is not null)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (_watchingHidden || !_model.Games.InSession) return;
        if (!ConfirmDialog.Ask(this, Loc.T("games.background.title"), Loc.T("games.background.ask"), Loc.T("games.background.keep")))
            return;
        e.Cancel = true;
        _watchingHidden = true;
        _model.Games.SessionEnded += () => Dispatcher.BeginInvoke(Close);
        Hide();
    }

    private bool _watchingHidden;

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _model.Games.Recover(); // A finished game must not leave its profile behind.
        _model.Monitor.Dispose();
    }

    private async Task OptimizeAsync()
    {
        if (await _model.OptimizeAsync() is { } found) await ReviewAsync(found, "optimization.nothing");
    }

    internal Task ReviewAsync(IReadOnlyList<Candidate> candidates, string whenEmpty = "review.nothingPicked", PathGuard? guard = null)
    {
        if (candidates.Count == 0)
        {
            _model.ShowMessage(whenEmpty);
            return Task.CompletedTask;
        }

        var review = new ReviewViewModel(guard ?? _model.Guard, _model.Store);
        var window = new ReviewWindow(review, candidates) { Owner = this };
        window.ShowDialog();
        _model.AfterChanges();
        if (review.HasResult) _model.ShowResult(review.Result);
        // Later, so the page that asked for the review has finished with it first.
        if (window.WantsElevation) _ = Dispatcher.BeginInvoke(RequestElevation, System.Windows.Threading.DispatcherPriority.Background);
        return Task.CompletedTask;
    }

    /// <summary>A finished operation's message belongs to the page it came from.</summary>
    private void OnPageChanged(object sender, SelectionChangedEventArgs e)
    {
        // Lists and tabs inside a page raise the same event.
        if (e.OriginalSource == Nav && _model is not null)
        {
            if (Nav.SelectedItem != FolderTab) FolderView.Origin = null;
            WatchProcesses();
            _model.Activity.Front = FrontPage();
        }
        if (e.OriginalSource == Nav && Nav.SelectedIndex == 0) _model?.RefreshOverview();
        if (e.OriginalSource == Nav && _model is { IsBusy: false }) _model.ClearMessage();
        if (e.OriginalSource == Nav) AnalyzeIfShown();
    }

    private void AnalyzeIfShown()
    {
        if (_model is not null && Nav.SelectedItem == StorageTab && StorageTabs.SelectedIndex == 3) _ = _model.EnsureAnalyzedAsync();
    }

    private WorkingViewModel? FrontPage() => Nav.SelectedItem switch
    {
        var tab when tab == FolderTab => _model.FolderScan,
        var tab when tab == UnusedTab => _model.Unused,
        var tab when tab == AppsTab => _model.Apps,
        var tab when tab == BinTab => _model.RecycleBin,
        var tab when tab == DeveloperTab => _model.Developer,
        var tab when tab == AiTab => _model.Ai,
        var tab when tab == TasksTab => _model.Tasks,
        var tab when tab == WindowsTab => _model.WindowsSpace,
        var tab when tab == DriversTab => _model.Drivers,
        var tab when tab == SystemTab => _model.Tuning,
        var tab when tab == HistoryTab => _model.History,
        var tab when tab == GamesTab => null,
        _ => _model, // The dashboard and Storage share the drive scan.
    };

    private void OnFind(object sender, ExecutedRoutedEventArgs e)
    {
        if (SearchBox.FindVisible(Nav) is not { } box) return;
        box.Focus();
        box.SelectAll();
    }

    private void CanRefreshPage(object sender, CanExecuteRoutedEventArgs e) =>
        e.CanExecute = _model is { IsIdle: true, Activity.Front: not { IsBusy: true } } && !_refreshingPage;

    private async void OnRefreshPage(object sender, ExecutedRoutedEventArgs e)
    {
        if (_refreshingPage || _model.IsBusy) return;
        _refreshingPage = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var tab = Nav.SelectedItem;
            if (tab == StorageTab)
            {
                switch (StorageTabs.SelectedIndex)
                {
                    case 2:
                        await _model.ScanAsync();
                        if (_model.LastScan is { Canceled: false }) await _model.FindDuplicatesAsync();
                        break;
                    case 3: await _model.AnalyzeAsync(); break;
                    case 4: _model.Changes.Refresh(); break;
                    default: await _model.ScanAsync(); break;
                }
            }
            else if (tab == FolderTab) await _model.FolderScan.RescanAsync();
            else if (tab == UnusedTab) await UnusedView.RefreshPageAsync();
            else if (tab == AppsTab) await _model.Apps.ReloadAsync();
            else if (tab == BinTab) await _model.RecycleBin.ReloadAsync();
            else if (tab == DeveloperTab) await DeveloperView.RefreshPageAsync();
            else if (tab == AiTab) await _model.Ai.LoadAsync();
            else if (tab == TasksTab) await TasksView.RefreshPageAsync();
            else if (tab == WindowsTab)
            {
                _model.StorageSense.Reload();
                await _model.WindowsSpace.LoadAsync();
            }
            else if (tab == GamesTab)
            {
                await _model.Games.LoadAsync();
                await _model.Games.FindGamesAsync();
                await _model.Monitor.TickAsync();
            }
            else if (tab == DriversTab) await _model.Drivers.LoadAsync();
            else if (tab == SystemTab) await SystemView.RefreshPageAsync();
            else if (tab == HistoryTab) _model.History.Reload();
            else await _model.RefreshDashboardAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or Win32Exception or System.Runtime.InteropServices.COMException)
        {
            App.Log.Error("refresh", exception);
            ConfirmDialog.Inform(this, Loc.T("app.refresh"), Loc.F("storage.scan.failed", exception.Message));
        }
        finally
        {
            _refreshingPage = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Each source opens the page that reviews it; the overview itself changes nothing (STO-18).</summary>
    internal Task OpenFolderScanAsync(string folder)
    {
        ShowFolders();
        return _model.FolderScan.ScanAsync(folder);
    }

    /// <summary>The Apps page removes it, with its own checks and questions.</summary>
    internal void ShowApp(string name)
    {
        _model.Apps.Search = name;
        Nav.SelectedItem = AppsTab;
    }

    /// <summary>Remembers the page that sent the user to Folder scan, which otherwise offers no way back to it.</summary>
    private void ShowFolders()
    {
        if (Nav.SelectedItem != FolderTab) FolderView.Origin = Nav.SelectedItem as TabItem;
        Nav.SelectedItem = FolderTab;
    }

    private void CanGoBack(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = FolderView?.Origin is not null;

    private void OnBack(object sender, ExecutedRoutedEventArgs e)
    {
        if (FolderView.Origin is not { } origin) return;
        Nav.SelectedItem = origin;
        origin.Focus(); // The button that had the focus is gone with its page.
    }

    private void OnFreeSource(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not FreeSourceRow row) return;
        var kind = row.Source.Kind;
        switch (kind)
        {
            case FreeSourceKind.Recommendations or FreeSourceKind.LargeFiles or FreeSourceKind.Duplicates:
                Nav.SelectedItem = StorageTab;
                StorageTabs.SelectedIndex = kind switch
                {
                    FreeSourceKind.LargeFiles => 1,
                    FreeSourceKind.Duplicates => 2,
                    _ => 3,
                };
                break;
            case FreeSourceKind.Downloads:
                _ = OpenFolderScanAsync(AreaRoots.ForCurrentUser().Downloads[0]);
                break;
            case FreeSourceKind.Developer: Nav.SelectedItem = DeveloperTab; break;
            case FreeSourceKind.RecycleBin: Nav.SelectedItem = BinTab; break;
            case FreeSourceKind.Windows: Nav.SelectedItem = WindowsTab; break;
        }
    }

    private async void OnScan(object sender, RoutedEventArgs e) => await _model.ScanAsync();

    private void OnCancel(object sender, RoutedEventArgs e) => _model.Activity.Cancel();

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(this) == true) _model.ScanPath = dialog.FolderName;
    }

    private async void OnOptimize(object sender, RoutedEventArgs e) => await OptimizeAsync();

    private async void OnFindDuplicates(object sender, RoutedEventArgs e) => await _model.FindDuplicatesAsync();

    private async void OnAnalyze(object sender, RoutedEventArgs e) => await _model.AnalyzeAsync();

    private async void OnReviewLarge(object sender, RoutedEventArgs e) => await ReviewAsync(_model.SelectedLargeFiles());

    private async void OnReviewRecommendations(object sender, RoutedEventArgs e) =>
        await ReviewAsync(_model.SelectedRecommendations());

    private async void OnReviewDuplicates(object sender, RoutedEventArgs e)
    {
        if (_model.SelectedDuplicates() is { } candidates) await ReviewAsync(candidates);
        else _model.ShowMessage("storage.duplicates.keepOne");
    }

    private async void OnMapDrive(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is DriveRow drive) await _model.MapDriveAsync(drive.Root);
    }

    /// <summary>A card on the dashboard opens the page that deals with its area.</summary>
    private async void OnArea(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not AreaPart part) return;
        switch (part.Area)
        {
            case DriveArea.Developer: Nav.SelectedItem = DeveloperTab; break;
            case DriveArea.AiFiles: Nav.SelectedItem = AiTab; break;
            case DriveArea.RecycleBin: Nav.SelectedItem = BinTab; break;
            case DriveArea.Apps:
                Nav.SelectedItem = AppsTab;
                break;
            case DriveArea.Downloads:
                await OpenFolderScanAsync(AreaRoots.ForCurrentUser().Downloads[0]);
                break;
            case DriveArea.Cloud when AreaRoots.CloudFolders() is [var cloud, ..]:
                await OpenFolderScanAsync(cloud);
                break;
        }
    }

    private void OnFolderSelected(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        _model.Explain((e.NewValue as FolderRow)?.Path);

    private void OnFileSelected(object sender, SelectionChangedEventArgs e) =>
        _model.Explain((((ListBox)sender).SelectedItem as FileRow)?.Path);

    private void OnRecommendationSelected(object sender, SelectionChangedEventArgs e) =>
        _model.Explain((((ListBox)sender).SelectedItem as RecommendationRow)?.Recommendation.Files.FirstOrDefault()?.Path);

    private void OnChangeSelected(object sender, SelectionChangedEventArgs e) =>
        _model.Explain((((ListBox)sender).SelectedItem as ChangeRow)?.Path);

    /// <summary>The explanation belongs to the list it was picked from.</summary>
    private void OnStorageTab(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != sender) return;
        _model?.Explain(null);
        AnalyzeIfShown();
    }

    // Not a file, so there is no Recycle Bin or History to bring it back from.
    private void OnDeleteSnapshot(object sender, RoutedEventArgs e)
    {
        if (_model.Changes.From is { } older && ConfirmDialog.Ask(this, Loc.T("storage.changes.delete"),
                Loc.F("storage.changes.delete.warning", older.Name), Loc.T("storage.changes.delete"))) _model.Changes.DeleteOlder();
    }

    private async void OnTreemap(object sender, RoutedEventArgs e)
    {
        if (_model.LastScan is not { } scan) return;
        ShowFolders();
        await _model.FolderScan.ShowAsync(scan);
    }

    private void OnMoveLarge(object sender, RoutedEventArgs e) =>
        OpenMove(_model.LargeFiles.Where(f => f.IsSelected).Select(f => f.Path));

    private void OnMoveFiles(object sender, RoutedEventArgs e) => OpenMove([]);

    private void OpenMove(IEnumerable<string> files)
    {
        var move = new MoveViewModel(_model.Guard, _model.Store);
        move.Add(files);
        new MoveWindow(move) { Owner = this }.ShowDialog();
        _model.AfterChanges();
    }

    private async void OnUndoAction(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is HistoryRow row) await UndoAsync(row);
    }

    private async Task UndoAsync(HistoryRow row)
    {
        // Elevated, a setting this session did not record is shown raw so a planted value can be recognised.
        var confirmed = _model.History.NeedsConfirmation(row);
        if (confirmed && !ConfirmDialog.Ask(this, Loc.T("history.undo.action"),
                Loc.F("history.undo.unverified", Environment.NewLine, row.Action.Path, row.Action.OldValue ?? ""))) return;
        await _model.History.UndoAsync(row, wholeRun: false, confirmed);
    }

    private async void OnUndoRun(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is HistoryRow row) await _model.History.UndoAsync(row, wholeRun: true);
    }

    private void OnClearHistory(object sender, RoutedEventArgs e)
    {
        // A running game session needs its history entries to put the settings back.
        if (_model.Games.InSession)
        {
            ConfirmDialog.Inform(this, Loc.T("history.clear"), Loc.T("history.clear.session"));
            return;
        }
        if (ConfirmDialog.Ask(this, Loc.T("history.clear"), Loc.T("history.clear.warning")))
        {
            _model.History.Clear();
            _model.Log?.Clear(); // It can name paths the user worked on (QR-05, QR-08).
            _model.CrashedLastTime = false;
        }
    }
}
