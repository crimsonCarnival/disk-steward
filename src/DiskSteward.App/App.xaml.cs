using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DiskSteward.App.ViewModels;
using DiskSteward.App.Views;
using DiskSteward.Core;

namespace DiskSteward.App;

public partial class App : Application
{
    private const int ElevationDeclined = 1223;
    private const string AppMutex = @"Local\stewardex", WidgetMutex = @"Local\stewardex-widget";
    private Mutex? _singleInstance, _widgetMutex;

    private static string LanguageFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "stewardex", "language.txt");

    /// <summary>Unexpected errors go here (QR-08). History protects files; this explains what went wrong.</summary>
    internal static LocalLog Log { get; } = new(LocalLog.DefaultDirectory);

    private bool _tracksRun;
    private ResourceDictionary? _brandPalette;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Drawing on the graphics card costs about 40 MB for its driver and buffers, a lot for mostly still pages.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        ApplyTheme();
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("interface", args.Exception);
            // The change code catches its own failures and journals intent first, so the window can stay open.
            args.Handled = true;
            MessageBox.Show(Loc.F("crash.message", Log.CurrentFile), Loc.T("app.title"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception error) Log.Error("process", error);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("background", args.Exception);
            args.SetObserved();
        };

        Loc.Instance.Use(File.Exists(LanguageFile)
            ? File.ReadAllText(LanguageFile).Trim()
            : CultureInfo.InstalledUICulture.TwoLetterISOLanguageName);

        // The widget started at sign-in only reads, so it never asks for administrator access.
        if (e.Args is ["--widget"])
        {
            RunWidgetOnly();
            return;
        }

        // The app runs with the user's own rights. Features that need more offer a restart as administrator (QR-03).
        // "--no-elevate" is still accepted from older shortcuts and changes nothing.
        var identity = WindowsIdentity.GetCurrent();
        var elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        string? After(string option) => Array.IndexOf(e.Args, option) is var at and >= 0 && at + 1 < e.Args.Length ? e.Args[at + 1] : null;
        var startedBy = After("--for-user");
        var otherAccount = elevated && startedBy is not null && startedBy != identity.User!.Value;

        if (e.Args is ["--compare-scans", var drive])
        {
            ScanComparison.Run(drive);
            Shutdown();
            return;
        }

        var preview = e.Args.Contains("--preview");
        _singleInstance = new Mutex(initiallyOwned: true, AppMutex, out var first);
        // A second start asks the running app to come to the front, then leaves.
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\stewardex-show");
        var showPreview = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\stewardex-preview");
        if (!first)
        {
            (preview ? showPreview : show).Set();
            Shutdown();
            return;
        }

        _tracksRun = true;
        var crashed = Log.Started();
        var history = new HistoryStore(HistoryStore.DefaultDirectory);
        var opened = DateTime.UtcNow;
        var viewModel = new MainViewModel(PathGuard.ForCurrentUser(), history, elevated,
            SaveLanguage) { OtherAccount = otherAccount, Log = Log, CrashedLastTime = crashed && Log.HasEntries };
        var window = new MainWindow(viewModel) { RestartAsAdministrator = RestartElevated };
        _widgetMutex = new Mutex(initiallyOwned: true, WidgetMutex, out var ownsWidget);
        window.OwnsWidget = ownsWidget;
        viewModel.Monitor.Ticked += window.SyncWidget;
        Listen(show, () => window.OpenFromWidgetAsync(preview: false));
        Listen(showPreview, () => window.OpenFromWidgetAsync(preview: true));
        // A game's settings are restored from history, by Recover and on closing, so its run must be settled by then.
        if (viewModel.Games.InSession) viewModel.SettleHistory(opened);
        window.Show();
        if (After("--tab") is { } place) window.OpenPlace(place);
        viewModel.Games.Recover();
        viewModel.Monitor.Start();
        if (preview) _ = window.OpenFromWidgetAsync(preview: true);
        viewModel.LoadHistory(opened);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        if (_tracksRun) Log.Stopped();
        base.OnExit(e);
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
            Dispatcher.InvokeAsync(ApplyTheme);
    }

    private void ApplyTheme()
    {
#pragma warning disable WPF0001 // WPF exposes ThemeMode through its Fluent theme API.
        ThemeMode = SystemParameters.HighContrast ? ThemeMode.System : ThemeMode.Dark;
#pragma warning restore WPF0001
        if (SystemParameters.HighContrast)
        {
            if (_brandPalette is not null) Resources.MergedDictionaries.Remove(_brandPalette);
            _brandPalette = null;
        }
        else if (_brandPalette is null)
        {
            _brandPalette = new ResourceDictionary { Source = new Uri("/DiskSteward;component/BrandPalette.xaml", UriKind.Relative) };
            Resources.MergedDictionaries.Add(_brandPalette);
        }
    }

    private void Listen(EventWaitHandle signal, Func<Task> action) => ThreadPool.RegisterWaitForSingleObject(
        signal, (_, _) => Dispatcher.InvokeAsync(action), null, Timeout.Infinite, executeOnlyOnce: false);

    private void RunWidgetOnly()
    {
        _widgetMutex = new Mutex(initiallyOwned: true, WidgetMutex, out var first);
        if (!first)
        {
            Shutdown();
            return;
        }

        // Alerts come from the app while it is open, so they are not shown twice.
        var monitor = new MonitorViewModel(new MonitorStore(MonitorStore.DefaultFile), () =>
        {
            if (!Mutex.TryOpenExisting(AppMutex, out var app)) return true;
            app.Dispose();
            return false;
        });
        if (!monitor.WidgetOn) monitor.WidgetOn = true;
        var widget = new WidgetWindow(monitor, preview =>
            Process.Start(Environment.ProcessPath!, preview ? "--preview" : ""));
        monitor.Ticked += () =>
        {
            if (!monitor.WidgetOn) Shutdown();
        };
        widget.Show();
        monitor.Start();
    }

    /// <summary>
    /// Starts an elevated copy and closes this one. The single-instance lock is released first, or the new
    /// copy would hand over to this one and exit. False when the user declines the UAC prompt; this copy then
    /// keeps running with the user's rights.
    /// </summary>
    private bool RestartElevated(string place)
    {
        _singleInstance?.Dispose();
        _widgetMutex?.Dispose();
        // This copy ends normally; its marker must be gone before the new copy looks for it.
        Log.Stopped();
        _tracksRun = false;
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            // The elevated copy compares this with its own account: UAC may sign in as another administrator.
            start.ArgumentList.Add("--for-user");
            start.ArgumentList.Add(WindowsIdentity.GetCurrent().User!.Value);
            start.ArgumentList.Add("--tab");
            start.ArgumentList.Add(place);
            Process.Start(start);
            Shutdown();
            return true;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ElevationDeclined)
        {
            _singleInstance = new Mutex(initiallyOwned: true, AppMutex, out _);
            _widgetMutex = new Mutex(initiallyOwned: true, WidgetMutex, out _);
            Log.Started();
            _tracksRun = true;
            return false;
        }
    }

    private static void SaveLanguage(string language)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LanguageFile)!);
        File.WriteAllText(LanguageFile, language);
    }
}
