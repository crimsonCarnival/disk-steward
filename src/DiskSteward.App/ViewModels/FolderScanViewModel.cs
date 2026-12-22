using System.Collections.ObjectModel;
using System.IO;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed record ScanRow(MapEntry Entry, DriveArea Area, bool Mostly)
{
    public string Name => Entry.Name;
    public string Path => Entry.Path;
    public string Size => Loc.Size(Entry.Bytes);
    public double Percent => Entry.Share * 100;
    public string PercentText => Entry.Share.ToString("P1", Loc.Instance.Culture);
    public string Icon => Entry.IsFolder ? "\uE8B7" : "\uE8A5";
    public string Detail => Entry.Folder is { } f
        ? Loc.F("storage.recommendations.files", f.FileCount.ToString("N0", Loc.Instance.Culture))
        : Loc.T($"category.{Categorizer.Of(Entry.Name)}");

    /// <summary>Empty for Other. Says "mostly" when the folder only holds that area.</summary>
    public string AreaName => Area == DriveArea.Other ? ""
        : Mostly ? Loc.F("scan.mostly", Loc.T($"area.{Area}"))
        : Loc.T($"area.{Area}");

    /// <summary>The detail line, naming the area so that colour is never the only cue.</summary>
    public string Caption => AreaName.Length == 0 ? Detail : $"{Detail} · {AreaName}";
}

public sealed class FolderScanViewModel : Observable
{
    private CancellationTokenSource? _work;
    private ScanResult? _scan;
    private FolderMap? _map;
    private AreaClassifier? _areas;
    private IReadOnlyDictionary<string, DriveArea>? _folderAreas;
    private (string Key, object[] Args)? _message;

    public ObservableCollection<FolderNode> Crumbs { get; } = [];
    public ObservableCollection<ScanRow> Rows { get; } = [];

    /// <summary>Raised after <see cref="Rows"/> is rebuilt, so the treemap can be redrawn once.</summary>
    public event Action? Changed;

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set { Set(ref _isBusy, value); Notify(nameof(IsIdle)); } }
    public bool IsIdle => !IsBusy;

    public bool CanGoUp => Crumbs.Count > 1;
    public bool HasScan => _scan is not null;
    public string Hint => _scan is null && !IsBusy ? Loc.T("scan.drop") : "";
    public string Message => _message is { } m ? Loc.F(m.Key, m.Args) : "";

    public string Summary => Crumbs.LastOrDefault() is { } folder
        ? Loc.F("scan.summary", Loc.Size(folder.Bytes), folder.FileCount.ToString("N0", Loc.Instance.Culture))
        : "";

    public string Warning => string.Join(" ",
        new[] { ScanNotes.Warning(_scan), ScanNotes.Facts(_scan) }.Where(s => s.Length > 0));

    public async Task ScanAsync(string path)
    {
        if (IsBusy) return;
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
        {
            Say("storage.scan.invalid");
            return;
        }

        IsBusy = true;
        using var source = _work = new CancellationTokenSource();
        try
        {
            var root = NativeFile.LongPath(Path.GetFullPath(path));
            var progress = new Progress<ScanProgress>(p =>
            {
                if (IsBusy) Say("scan.progress", p.Files.ToString("N0", Loc.Instance.Culture), p.CurrentPath);
            });
            Say("scan.progress", "0", root);
            var (scanned, areas, folders) = await Task.Run(() =>
            {
                var result = DriveScanner.Scan(root, progress, source.Token);
                var (areas, folders) = Areas(result);
                return (result, areas, folders);
            });
            Load(scanned, areas, folders);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say("storage.scan.failed", e.Message);
        }
        finally
        {
            _work = null;
            IsBusy = false;
            Notify(string.Empty);
        }
    }

    public async Task RescanAsync()
    {
        if (IsBusy || _scan is not { } scan) return;
        var path = Crumbs.Skip(1).Select(folder => folder.Path).ToArray();
        await ScanAsync(scan.Root.Path);
        if (ReferenceEquals(scan, _scan) || _scan is not { Canceled: false }) return;
        foreach (var step in path)
        {
            var next = Crumbs[^1].Children.FirstOrDefault(node => node.Path.Equals(step, StringComparison.OrdinalIgnoreCase));
            if (next is null) break;
            Open(next);
        }
    }

    /// <summary>Draws a scan made elsewhere.</summary>
    public async Task ShowAsync(ScanResult scan)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var (areas, folders) = await Task.Run(() => Areas(scan));
            Load(scan, areas, folders);
        }
        finally
        {
            IsBusy = false;
            Notify(string.Empty);
        }
    }

    private static (AreaClassifier, IReadOnlyDictionary<string, DriveArea>) Areas(ScanResult scan)
    {
        var areas = new AreaClassifier(AreaRoots.ForCurrentUser(), scan.Files);
        return (areas, DriveMap.ForFolders(scan, areas));
    }

    private void Load(ScanResult scan, AreaClassifier areas, IReadOnlyDictionary<string, DriveArea> folders)
    {
        (_scan, _areas, _folderAreas, _map, _message) = (scan, areas, folders, new FolderMap(scan), null);
        Crumbs.Clear();
        Crumbs.Add(scan.Root);
        Show();
    }

    private About? _about;
    public About? About { get => _about; private set => Set(ref _about, value); }
    public void Explain(string? path) => About = ViewModels.About.Of(path);

    public void Cancel() => _work?.Cancel();

    public void Open(FolderNode folder)
    {
        var index = Crumbs.IndexOf(folder);
        if (index >= 0)
            while (Crumbs.Count > index + 1) Crumbs.RemoveAt(Crumbs.Count - 1);
        else Crumbs.Add(folder);
        Show();
    }

    public void Up()
    {
        if (CanGoUp) Open(Crumbs[^2]);
    }

    public void Refresh()
    {
        if (_map is not null) Show();
        Explain(About?.Path);
        Notify(string.Empty);
    }

    private void Show()
    {
        Rows.Clear();
        About = null;
        foreach (var entry in _map!.Of(Crumbs[^1]))
        {
            var own = _areas!.Of(entry.IsFolder ? entry.Path : Crumbs[^1].Path);
            var area = entry.IsFolder ? _folderAreas![entry.Path] : own;
            Rows.Add(new ScanRow(entry, area, Mostly: area != own));
        }
        Notify(string.Empty);
        Changed?.Invoke();
    }

    private void Say(string key, params object[] args)
    {
        _message = (key, args);
        Notify(nameof(Message));
    }
}
