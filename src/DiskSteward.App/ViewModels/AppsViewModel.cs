using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

/// <summary>What the disk says about an entry of the app list, read once when the list loads.</summary>
/// <param name="Leftover">Its files are gone and only the entry remains.</param>
/// <param name="OnlyFolder">It has no usable uninstaller, but its folder is there and may be cleaned up file by file.</param>
public sealed record AppState(bool Leftover = false, bool OnlyFolder = false, string? Logo = null);

public sealed class AppRow(InstalledApp app, DateTime? lastRun, long? measured = null, AppState? state = null)
{
    public bool Leftover => state?.Leftover == true;
    public bool OnlyFolder => state?.OnlyFolder == true;
    public string? Logo => state?.Logo;
    /// <summary>Without a recorded icon, the plain program icon.</summary>
    public string Icon => app.Icon.Length > 0 && !Leftover ? app.Icon : ".exe";
    public InstalledApp App => app;
    public string Name => app.Name;
    public string Detail => string.Join("  ", new[] { app.Store ? Loc.T("apps.store") : "", app.Publisher, app.Version }
        .Where(s => s.Length > 0));
    // What the app reports and what the last scan measured can differ a lot, so both are shown when known (SYS-03).
    public string Size => Leftover ? Loc.T("apps.leftover") : app.Bytes is { } bytes ? Loc.F("apps.reported", Loc.Size(bytes))
        : measured is { } m ? Loc.F("apps.measured", Loc.Size(m)) : Loc.T("apps.noSize");
    public string Measured => !Leftover && app.Bytes is not null && measured is { } m ? Loc.F("apps.measured", Loc.Size(m)) : "";
    /// <summary>A leftover takes no space, whatever its installer once reported.</summary>
    public long? Bytes => Leftover ? 0 : app.Bytes ?? measured;
    public string Installed => app.Installed is { } date ? Loc.F("apps.installed", date.ToString("d", Loc.Instance.Culture)) : "";

    // Only a trace says anything. Its absence is not evidence that the app is unused.
    public string Usage => lastRun is not { } when ? Loc.T("apps.noTrace")
        : Loc.F(DateTime.UtcNow - when > TimeSpan.FromDays(90) ? "apps.maybe" : "apps.lastRun",
            when.ToLocalTime().ToString("d", Loc.Instance.Culture));
}

/// <summary>Installed desktop and Store apps, removed from here without a detour through Windows Settings.</summary>
public sealed class AppsViewModel(bool elevated) : WorkingViewModel
{
    private const int UserCanceled = 1602, RestartNeeded = 3010, RestartStarted = 1641, ElevationDeclined = 1223;
    // Many uninstallers hand over to a copy of themselves and exit at once, before the app has left the list.
    private static readonly TimeSpan ListDelay = TimeSpan.FromSeconds(15);

    private static readonly string BackupFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "stewardex", "removed-entries");

    private IReadOnlyList<(InstalledApp App, DateTime? LastRun, AppState State)> _apps = [];
    private (string Key, object[] Args)? _message;

    /// <summary>The last drive scan, for the measured size of each app's folder.</summary>
    public Func<ScanResult?>? LastScan { get; init; }

    public ObservableCollection<AppRow> Apps { get; } = [];
    public bool Loaded { get; private set; }

    public override string PageKey => "nav.apps";

    protected override void BusyChanged()
    {
        base.BusyChanged();
        Notify(nameof(EmptyHint));
    }

    private int _sortIndex;
    public int SortIndex { get => _sortIndex; set { Set(ref _sortIndex, value); Show(); } }

    private string _search = "";
    public string Search { get => _search; set { Set(ref _search, value); Show(); } }

    protected override string Outcome => _message is { } m ? Loc.F(m.Key, m.Args) : "";
    public string EmptyHint => Loaded && IsIdle && Apps.Count == 0 ? Loc.T("apps.none") : "";
    public string Shown => !Loaded ? "" : Loc.F("apps.shown", Apps.Count.ToString("N0", Loc.Instance.Culture),
        Loc.Size(Apps.Sum(a => a.Bytes ?? 0)));

    public async Task LoadAsync()
    {
        if (IsDoing("apps.loading")) return;
        using var job = Begin("apps.loading");
        var light = Application.Current?.TryFindResource("TextFillColorPrimary") is System.Windows.Media.Color { R: < 128 };
        _apps = await Task.Run(() =>
        {
            var traces = UsageTraces.Read(Registry.CurrentUser);
            var guard = PathGuard.ForCurrentUser();
            return InstalledApps.Read(Registry.CurrentUser, Registry.LocalMachine)
                .Concat(StoreApps.Read(new ProcessToolRunner(TimeSpan.FromMinutes(1)), Environment.SystemDirectory))
                .Select(app => (app, UsageTraces.ForApp(app, traces), StateOf(app, guard, light)))
                .ToList();
        });
        Loaded = true;
        Show();
    }

    public Task ReloadAsync()
    {
        _message = null;
        return LoadAsync();
    }

    private static AppState StateOf(InstalledApp app, PathGuard guard, bool light) =>
        app.Store ? new(Logo: StoreApps.Logo(app.InstallFolder, light))
        : new(IsLeftover(app), PlanFor(app) is null && Directory.Exists(app.InstallFolder) && !guard.IsProtected(app.InstallFolder));

    private static bool IsLeftover(InstalledApp app) =>
        Uninstaller.IsLeftover(app, File.Exists, Directory.Exists, Environment.SystemDirectory);

    private static UninstallPlan? PlanFor(InstalledApp app) => Uninstaller.Plan(app, File.Exists, Environment.SystemDirectory);

    /// <summary>What to ask before removing it. It says whether the app's own window will open.</summary>
    public static string Question(AppRow row) =>
        row.Leftover ? Loc.F("apps.warning.leftover", row.Name, row.App.InstallFolder) : Loc.F(row.App.Store || PlanFor(row.App) is { Quiet: true } ? "apps.warning.quiet" : "apps.warning.window", row.Name);

    /// <summary>Why it cannot be removed from here, as a resource key. Null when it can.</summary>
    public string? Blocked(AppRow row) =>
        row.Leftover ? null
        : row.App.Store ? (row.App.Package.Length == 0 ? "apps.blocked.command" : null)
        : !Uninstaller.MayRun(row.App, elevated) ? "apps.blocked.elevated"
        : row.OnlyFolder ? "apps.blocked.folder"
        : PlanFor(row.App) is null ? "apps.blocked.command"
        : null;

    public async Task UninstallAsync(AppRow row)
    {
        if (IsBusy) return;
        if (Blocked(row) is { } reason)
        {
            Say(reason, row.Name);
            return;
        }
        // An uninstaller is another program and may wait for the user, so waiting for it can be given up.
        using var job = Begin("apps.running", cancelable: !row.App.Store && !row.Leftover, args: row.Name);
        try
        {
            if (row.Leftover) await ForgetAsync(row);
            else if (row.App.Store) await RemoveStoreAsync(row);
            else await RunAsync(row, PlanFor(row.App)!, job.Token);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ElevationDeclined)
        {
            Say("apps.canceled", row.Name);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            Say("apps.failed", row.Name, e.Message);
        }
        catch (OperationCanceledException)
        {
            Say("apps.notWaiting", row.Name);
        }
    }

    private async Task RemoveStoreAsync(AppRow row)
    {
        var result = await Task.Run(() => StoreApps.Remove(new ProcessToolRunner(), Environment.SystemDirectory, row.App.Package));
        if (result is null) Say("apps.blocked.command", row.Name);
        else if (result.ExitCode != 0) Say("apps.failed", row.Name, result.Output.Trim());
        else
        {
            await LoadAsync();
            Say("apps.removed", row.Name);
        }
    }

    /// <summary>Takes an entry whose app is gone out of Windows' list. It is saved first, so opening that file brings it back.</summary>
    private async Task ForgetAsync(AppRow row)
    {
        Directory.CreateDirectory(BackupFolder);
        var backup = Path.Combine(BackupFolder, $"{DateTime.Now:yyyyMMdd-HHmmss}.reg");
        // Looked at again: the app may have been installed anew since the list was read.
        if (Uninstaller.ForgetEntry(row.App.Key, backup) is not { } steps || !await Task.Run(() => IsLeftover(row.App)))
        {
            Say("apps.still", row.Name);
            return;
        }
        var reg = Path.Combine(Environment.SystemDirectory, "reg.exe");
        var saved = await Task.Run(() => new ProcessToolRunner().Run(reg, steps.Save, CancellationToken.None));
        if (saved.ExitCode != 0 || !File.Exists(backup))
        {
            Say("apps.failed", row.Name, saved.Output.Trim());
            return;
        }
        var start = new ProcessStartInfo(reg, steps.Remove) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
        if (!row.App.PerUser && !elevated) start.Verb = "runas"; // Entries for all users belong to administrators.
        using var process = Process.Start(start);
        if (process is not null) await process.WaitForExitAsync();
        await LoadAsync();
        if (_apps.Any(a => a.App.Key == row.App.Key)) Say("apps.still", row.Name);
        else Say("apps.forgotten", row.Name, backup);
    }

    private async Task RunAsync(AppRow row, UninstallPlan plan, CancellationToken ct)
    {
        // Through the shell, so an uninstaller that needs administrator rights gets Windows' own prompt instead of failing.
        var start = new ProcessStartInfo(plan.Launch.File, plan.Launch.Arguments)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(plan.Launch.File)!,
        };
        // Entries for all users can only be written by administrators. Per-user ones are never started elevated.
        if (!row.App.PerUser && !elevated) start.Verb = "runas";

        using var process = Process.Start(start);
        if (process is not null) await process.WaitForExitAsync(ct);
        var code = process?.ExitCode ?? 0;

        var waited = Stopwatch.StartNew();
        while (code == 0 && waited.Elapsed < ListDelay && await Task.Run(() => IsListed(row.App), ct)) await Task.Delay(500, ct);

        await LoadAsync();
        var still = _apps.Any(a => Same(a.App, row.App));
        Say(code is RestartNeeded or RestartStarted ? "apps.restart"
            : code == UserCanceled ? "apps.canceled"
            : still ? "apps.still" : "apps.removed", row.Name);
    }

    private static bool IsListed(InstalledApp app) =>
        InstalledApps.Read(Registry.CurrentUser, Registry.LocalMachine).Any(a => Same(a, app));

    private static bool Same(InstalledApp a, InstalledApp b) => !a.Store && a.Name == b.Name && a.Version == b.Version;

    public void Refresh()
    {
        Show();
        Notify(string.Empty);
    }

    private void Show()
    {
        Apps.Clear();
        var scan = LastScan?.Invoke();
        var found = _apps.Where(a => Search.Length == 0 || a.App.Name.Contains(Search, StringComparison.CurrentCultureIgnoreCase)
            || a.App.Publisher.Contains(Search, StringComparison.CurrentCultureIgnoreCase));
        var sorted = SortIndex switch
        {
            1 => found.OrderBy(a => a.App.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => found.OrderBy(a => a.LastRun is null).ThenBy(a => a.LastRun),
            _ => found.OrderByDescending(a => a.State.Leftover ? 0 : a.App.Bytes ?? MeasuredSize.Of(scan, a.App.InstallFolder) ?? -1),
        };
        foreach (var (app, lastRun, state) in sorted) Apps.Add(new AppRow(app, lastRun, MeasuredSize.Of(scan, app.InstallFolder), state));
        Notify(nameof(Shown));
        Notify(nameof(EmptyHint));
    }

    private void Say(string key, params object[] args)
    {
        _message = (key, args);
        Notify(nameof(Message));
    }
}
