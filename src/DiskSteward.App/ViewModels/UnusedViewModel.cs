using System.Collections.ObjectModel;
using System.IO;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed class UnusedViewModel : WorkingViewModel
{
    private static readonly int[] Months = [6, 12, 3];
    private const int MaxRows = 500;

    private ScanResult? _scan;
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
    public string FilesHint => Files.Count > 0 || IsBusy ? "" : Loc.T(_scan is null ? "unused.files.empty" : "unused.files.none");

    public string Found { get; private set; } = "";

    public async Task ScanAsync(string folder)
    {
        if (IsBusy) return;
        using var job = Begin("unused.files.scanning", cancelable: true);
        try
        {
            var root = NativeFile.LongPath(Path.GetFullPath(folder));
            _scan = await Task.Run(() => DriveScanner.Scan(root, null, job.Token));
            _message = null;
            ShowFiles();
            ScanMemory.ReleaseSoon();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say("storage.scan.failed", e.Message);
        }
        finally
        {
            Notify(nameof(Message));
        }
    }

    public Task RescanAsync() => _scan is { } scan ? ScanAsync(scan.Root.Path) : Task.CompletedTask;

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
