using System.Collections.ObjectModel;
using System.IO;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed class UnusedViewModel : WorkingViewModel, IScanHolder
{
    private static readonly int[] Months = [6, 12, 3];
    private const int MaxRows = 500;

    private ScanResult? _scan;
    private string? _freed; // The folder of a scan that was cleared.
    private (string Key, object[] Args)? _message;

    public ObservableCollection<FileRow> Files { get; } = [];

    public override string PageKey => "nav.unused";

    protected override void BusyChanged()
    {
        base.BusyChanged();
        Notify(nameof(FilesHint));
    }

    private int _ageIndex;
    public int AgeIndex { get => _ageIndex; set { Set(ref _ageIndex, value); ShowFiles(); } }

    protected override string Outcome => _message is { } m ? Loc.F(m.Key, m.Args) : "";
    public string FilesHint => Files.Count > 0 || IsBusy ? "" : _scan is not null ? Loc.T("unused.files.none")
        : _freed is not null ? Loc.F("scan.freed", _freed) : Loc.T("unused.files.empty");

    public string Found { get; private set; } = "";

    public async Task ScanAsync(string folder)
    {
        if (IsBusy) return;
        using var job = Begin("unused.files.scanning", cancelable: true);
        try
        {
            var root = NativeFile.LongPath(Path.GetFullPath(folder));
            var expected = ScanStatus.Expected(root);
            var progress = new Progress<ScanProgress>(p => job.Report(p, expected));
            _scan = await Task.Run(() => DriveScanner.Scan(root, progress, job.Token));
            _message = null;
            ShowFiles();
            ScanMemory.ReleaseSoon();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say("storage.scan.failed", ErrorText.Of(e));
        }
        finally
        {
            Notify(nameof(Message));
        }
    }

    public Task RescanAsync() => (_scan?.Root.Path ?? _freed) is { } folder ? ScanAsync(folder) : Task.CompletedTask;

    // Ticked files are a choice the user has not finished making.
    bool IScanHolder.CanFree => _scan is not null && IsIdle && !Files.Any(f => f.IsSelected);

    void IScanHolder.Free()
    {
        _freed = _scan!.Root.Path;
        _scan = null;
        ShowFiles();
    }

    public IReadOnlyList<Candidate> SelectedFiles() =>
        Files.Where(f => f.IsSelected).Select(ToCandidate).ToList();

    public static Candidate ToCandidate(FileRow file) => new(file.Path, file.Bytes, "reason.oldFile");

    public void AfterChanges()
    {
        foreach (var row in Files.Where(r => !File.Exists(r.Path)).ToList()) Files.Remove(row);
        Notify(nameof(FilesHint));
    }

    public void Refresh()
    {
        foreach (var row in Files) row.Refresh();
        ShowFound();
        Notify(string.Empty);
    }

    private IReadOnlyList<ScannedFile> _old = [];

    private void ShowFiles()
    {
        Files.Clear();
        _old = _scan is null ? [] : OldFiles.In(_scan, DateTime.UtcNow, Months[AgeIndex]);
        foreach (var file in _old.Take(MaxRows)) Files.Add(new FileRow(file.Path, file.Length, file.LastWriteUtc));
        ShowFound();
        Notify(nameof(FilesHint));
    }

    private void ShowFound()
    {
        Found = _scan is null ? "" : Loc.F("unused.files.found", _old.Count.ToString("N0", Loc.Instance.Culture),
            Loc.Size(_old.Sum(f => f.Length)), Files.Count.ToString("N0", Loc.Instance.Culture));
        Notify(nameof(Found));
    }

    private void Say(string key, params object[] args)
    {
        _message = (key, args);
        Notify(nameof(Message));
    }
}
