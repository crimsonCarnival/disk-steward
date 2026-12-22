using DiskSteward.Core;
using System.Windows.Threading;

namespace DiskSteward.App.ViewModels;

/// <summary>
/// A page that runs long work. Each piece of work is a <see cref="Job"/>, so everything that shows progress
/// (the activity strip, buttons, empty lists, the side rail) reads the same state.
/// </summary>
public abstract class WorkingViewModel : Observable
{
    // Loading one tab may overlap with loading another, so this is a list; the newest is the one described.
    private readonly List<Job> _jobs = [];

    private Job? Latest => _jobs.Count == 0 ? null : _jobs[^1];

    /// <summary>Resource key of the page's name, shown when its work is described on another page.</summary>
    public abstract string PageKey { get; }

    public bool IsBusy => _jobs.Count > 0;
    public bool IsIdle => !IsBusy;

    /// <summary>Resource key the running work started with. Buttons compare it with their own.</summary>
    public string Work => Latest?.Key ?? "";
    /// <summary>The row being worked on, for buttons inside lists.</summary>
    public string WorkTarget => Latest?.Target ?? "";
    public string WorkText => Latest?.Text ?? "";
    /// <summary>Figures of the running scan, null until it reports some, so a quick scan shows no card.</summary>
    public ScanStatus? Scan => Latest?.Scan;
    public bool CanCancel => Latest?.CanCancel ?? false;
    internal DateTime? BusySince => _jobs.Count == 0 ? null : _jobs[0].StartedUtc;

    public void Cancel() => Latest?.Cancel();

    /// <summary>What the last piece of work did. Hidden while more work runs, so an old result never looks current.</summary>
    public string Message => IsBusy ? "" : Outcome;
    protected virtual string Outcome => "";

    protected bool IsDoing(string key) => _jobs.Any(j => j.Key == key);

    /// <summary>Marks the page busy until the result is disposed. The key is also the first text shown.</summary>
    protected Job Begin(string key, string target = "", bool cancelable = false, params object[] args)
    {
        var job = new Job(this, key, target, cancelable, args);
        _jobs.Add(job);
        BusyChanged();
        return job;
    }

    /// <summary>Overridden to refresh properties that depend on being busy.</summary>
    protected virtual void BusyChanged()
    {
        Notify(nameof(IsBusy));
        Notify(nameof(IsIdle));
        Notify(nameof(Work));
        Notify(nameof(WorkTarget));
        Notify(nameof(Message));
        TextChanged();
    }

    private void TextChanged()
    {
        Notify(nameof(WorkText));
        Notify(nameof(CanCancel));
        Notify(nameof(Scan));
    }

    protected sealed class Job : IDisposable
    {
        private readonly WorkingViewModel _page;
        private readonly CancellationTokenSource? _source;
        private (string Key, object[] Args) _text;

        internal Job(WorkingViewModel page, string key, string target, bool cancelable, object[] args)
        {
            (_page, Key, Target, _text) = (page, key, target, (key, args));
            _source = cancelable ? new CancellationTokenSource() : null;
            Token = _source?.Token ?? CancellationToken.None;
        }

        public string Key { get; }
        public string Target { get; }
        public DateTime StartedUtc { get; } = DateTime.UtcNow;
        public CancellationToken Token { get; }

        internal ScanStatus? Scan { get; private set; }

        internal bool CanCancel => _source is { IsCancellationRequested: false };
        internal string Text => Token.IsCancellationRequested ? Loc.T("busy.canceling") : Loc.F(_text.Key, _text.Args);

        /// <summary>Replaces the text. Ignored once finished: progress reports can arrive late.</summary>
        public void Report(string key, params object[] args)
        {
            if (!_page._jobs.Contains(this)) return;
            _text = (key, args);
            _page.TextChanged();
        }

        /// <summary>The strip gets the totals; the folder being read is on the scan card, where it does not push them out.</summary>
        public void Report(ScanProgress progress, long? expected)
        {
            Scan = ScanStatus.Of(progress, expected);
            Report("storage.scan.progress", Scan.Files, Scan.Size);
        }

        internal void Cancel()
        {
            if (!CanCancel) return;
            _source!.Cancel();
            _page.TextChanged();
        }

        public void Dispose()
        {
            if (!_page._jobs.Remove(this)) return;
            _source?.Dispose();
            _page.BusyChanged();
        }
    }
}

/// <summary>Getting the review window ready. It can be asked for from any page, so it belongs to none.</summary>
public sealed class PreparingViewModel : WorkingViewModel
{
    public override string PageKey => "optimization.preview.title";

    public async Task RunAsync(Func<Task> work)
    {
        using var job = Begin("optimization.preparing");
        await work();
    }
}

/// <summary>What the strip at the top of the window says: the open page's work, else whatever has run longest.</summary>
public sealed class ActivityViewModel : Observable
{
    private static readonly TimeSpan ShowElapsedAfter = TimeSpan.FromSeconds(3);

    private readonly IReadOnlyList<WorkingViewModel> _pages;
    // Twice a second: a tick that comes just before a full second would otherwise show it a second late.
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(0.5) };
    private WorkingViewModel? _front;

    public ActivityViewModel(params WorkingViewModel[] pages)
    {
        _pages = pages;
        _clock.Tick += (_, _) => Notify(nameof(Elapsed));
        foreach (var page in pages)
            page.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(WorkingViewModel.IsBusy) or nameof(WorkingViewModel.WorkText)) Update();
            };
    }

    /// <summary>The page on screen, or null for one that runs no long work.</summary>
    public WorkingViewModel? Front { get => _front; set { _front = value; Update(); } }

    private WorkingViewModel? Current => _front is { IsBusy: true } ? _front
        : _pages.Where(p => p.IsBusy).MinBy(p => p.BusySince);

    public bool IsBusy => Current is not null;
    public bool CanCancel => Current?.CanCancel ?? false;

    public string Text => Current is not { } page ? ""
        : page == _front || page is PreparingViewModel ? page.WorkText
        : Loc.F("busy.elsewhere", Loc.T(page.PageKey), page.WorkText);

    /// <summary>How many other pages are working too.</summary>
    public string More => _pages.Count(p => p.IsBusy) is var count and > 1 ? Loc.F("busy.more", count - 1) : "";

    /// <summary>A running clock shows that slow work has not stopped. Quick work does not need one.</summary>
    public string Elapsed => Current?.BusySince is { } since && DateTime.UtcNow - since is var time && time >= ShowElapsedAfter
        ? $"{(int)time.TotalMinutes}:{time.Seconds:00}" : "";

    public void Cancel() => Current?.Cancel();

    private void Update()
    {
        if (_clock.IsEnabled != IsBusy) _clock.IsEnabled = IsBusy;
        Notify(string.Empty);
    }
}
