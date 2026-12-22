using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed class AppRow(InstalledApp app, DateTime? lastRun, long? measured = null)
{
    public InstalledApp App => app;
    public string Name => app.Name;
    public string Detail => string.Join("  ", new[] { app.Store ? Loc.T("unused.apps.store") : "", app.Publisher, app.Version }
        .Where(s => s.Length > 0));
    // What the app reports and what the last scan measured can differ a lot, so both are shown when known (SYS-03).
    public string Size => app.Bytes is { } bytes ? Loc.F("unused.apps.reported", Loc.Size(bytes))
        : measured is { } m ? Loc.F("unused.apps.measured", Loc.Size(m)) : Loc.T("unused.apps.noSize");
    public string Measured => app.Bytes is not null && measured is { } m ? Loc.F("unused.apps.measured", Loc.Size(m)) : "";
    public long? Bytes => app.Bytes ?? measured;
    public string Installed => app.Installed is { } date ? Loc.F("unused.apps.installed", date.ToString("d", Loc.Instance.Culture)) : "";

    // Only a trace says anything. Its absence is not evidence that the app is unused.
    public string Usage => lastRun is not { } when ? Loc.T("unused.apps.noTrace")
        : Loc.F(DateTime.UtcNow - when > TimeSpan.FromDays(90) ? "unused.apps.maybe" : "unused.apps.lastRun",
            when.ToLocalTime().ToString("d", Loc.Instance.Culture));
}

public sealed class UnusedViewModel : WorkingViewModel
{
    private static readonly int[] Months = [6, 12, 3];
    private const int MaxRows = 500;

    private readonly bool _elevated;
    private ScanResult? _scan;
    private IReadOnlyList<(InstalledApp App, DateTime? LastRun)> _apps = [];
    private (string Key, object[] Args)? _message;

    public UnusedViewModel(bool elevated) => _elevated = elevated;

    /// <summary>The last drive scan, for the measured size of each app's folder.</summary>
    public Func<ScanResult?>? LastScan { get; init; }

    public ObservableCollection<FileRow> Files { get; } = [];
    public ObservableCollection<AppRow> Apps { get; } = [];
    public bool AppsLoaded { get; private set; }

    public override string PageKey => "nav.unused";

    protected override void BusyChanged()
    {
        base.BusyChanged();
        Notify(nameof(FilesHint));
    }

    private int _ageIndex;
    public int AgeIndex { get => _ageIndex; set { Set(ref _ageIndex, value); ShowFiles(); } }

    private int _sortIndex;
    public int SortIndex { get => _sortIndex; set { Set(ref _sortIndex, value); ShowApps(); } }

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

    public async Task LoadAppsAsync()
    {
        if (IsDoing("unused.apps.loading")) return;
        using var job = Begin("unused.apps.loading");
        _apps = await Task.Run(() =>
        {
            var traces = UsageTraces.Read(Registry.CurrentUser);
            return InstalledApps.Read(Registry.CurrentUser, Registry.LocalMachine)
                .Concat(StoreApps.Read(new ProcessToolRunner(TimeSpan.FromMinutes(1)), Environment.SystemDirectory))
                .Select(app => (app, UsageTraces.ForApp(app, traces)))
                .ToList();
        });
        AppsLoaded = true;
        ShowApps();
    }

    /// <summary>Starts the app's own uninstaller, or opens Windows' list when that cannot be done safely.</summary>
    public async Task UninstallAsync(AppRow row)
    {
        var launch = Uninstaller.MayRun(row.App, _elevated)
            ? Uninstaller.Parse(row.App.UninstallCommand, File.Exists, Environment.SystemDirectory)
            : null;
        if (launch is null)
        {
            OpenInstalledApps();
            return;
        }

        if (IsBusy) return;
        // The uninstaller is another program and may wait for the user, so waiting for it can be given up.
        using var job = Begin("unused.apps.running", cancelable: true, args: row.Name);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(launch.File, launch.Arguments) { UseShellExecute = false })!;
            await process.WaitForExitAsync(job.Token);
            await LoadAppsAsync();
            var still = _apps.Any(a => a.App.Name == row.App.Name && a.App.Version == row.App.Version);
            // 3010: Windows Installer finished and wants a restart.
            Say(process.ExitCode == 3010 ? "unused.apps.restart" : still ? "unused.apps.still" : "unused.apps.removed", row.Name);
        }
        catch (Win32Exception e)
        {
            Say("unused.apps.failed", e.Message);
        }
        catch (OperationCanceledException)
        {
            Say("unused.apps.notWaiting", row.Name);
        }
    }

    public void OpenInstalledApps()
    {
        Shell.Settings("ms-settings:appsfeatures");
        Say("unused.apps.settings");
    }

    public void AfterChanges()
    {
        foreach (var row in Files.Where(r => !File.Exists(r.Path)).ToList()) Files.Remove(row);
        Notify(nameof(FilesHint));
    }

    public void Refresh()
    {
        foreach (var row in Files) row.Refresh();
        ShowFound();
        ShowApps();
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

    private void ShowApps()
    {
        Apps.Clear();
        var scan = LastScan?.Invoke();
        var sorted = SortIndex switch
        {
            1 => _apps.OrderBy(a => a.App.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => _apps.OrderBy(a => a.LastRun is null).ThenBy(a => a.LastRun),
            _ => _apps.OrderByDescending(a => a.App.Bytes ?? MeasuredSize.Of(scan, a.App.InstallFolder) ?? -1),
        };
        foreach (var (app, lastRun) in sorted) Apps.Add(new AppRow(app, lastRun, MeasuredSize.Of(scan, app.InstallFolder)));
    }

    private void Say(string key, params object[] args)
    {
        _message = (key, args);
        Notify(nameof(Message));
    }
}
