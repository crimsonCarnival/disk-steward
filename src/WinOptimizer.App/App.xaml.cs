using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Windows;
using WinOptimizer.App.ViewModels;
using WinOptimizer.App.Views;
using WinOptimizer.Core;

namespace WinOptimizer.App;

public partial class App : Application
{
    private const int ElevationDeclined = 1223;
    private const string AppMutex = @"Local\stewardex", WidgetMutex = @"Local\stewardex-widget";
    private Mutex? _singleInstance, _widgetMutex;

    private static string LanguageFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "stewardex", "language.txt");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Loc.Instance.Use(File.Exists(LanguageFile)
            ? File.ReadAllText(LanguageFile).Trim()
            : CultureInfo.InstalledUICulture.TwoLetterISOLanguageName);

        // The widget started at sign-in only reads, so it never asks for administrator access.
        if (e.Args is ["--widget"])
        {
            RunWidgetOnly();
            return;
        }

        var elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        if (!elevated && !e.Args.Contains("--no-elevate") && TryRelaunchElevated(e.Args))
        {
            Shutdown();
            return;
        }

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

        var history = new HistoryStore(HistoryStore.DefaultDirectory);
        var interrupted = history.ReconcileInterrupted();
        var viewModel = new MainViewModel(PathGuard.ForCurrentUser(), history, elevated,
            interrupted.Count, SaveLanguage);
        var window = new MainWindow(viewModel);
        _widgetMutex = new Mutex(initiallyOwned: true, WidgetMutex, out var ownsWidget);
        window.OwnsWidget = ownsWidget;
        viewModel.Monitor.Ticked += window.SyncWidget;
        Listen(show, () => window.OpenFromWidgetAsync(preview: false));
        Listen(showPreview, () => window.OpenFromWidgetAsync(preview: true));
        window.Show();
        viewModel.Games.Recover();
        viewModel.Monitor.ShowProcesses = true;
        viewModel.Monitor.Start();
        if (preview) _ = window.OpenFromWidgetAsync(preview: true);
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

    /// <summary>False when the user declines the UAC prompt; the app then continues with limited access.</summary>
    private static bool TryRelaunchElevated(string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            Process.Start(start);
            return true;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ElevationDeclined)
        {
            return false;
        }
    }

    private static void SaveLanguage(string language)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LanguageFile)!);
        File.WriteAllText(LanguageFile, language);
    }
}
