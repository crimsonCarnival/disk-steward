using System.Collections.Concurrent;

namespace DiskSteward.Tests;

/// <summary>
/// Runs a test the way the app runs a page: whatever follows an <c>await</c> waits its turn on one thread. Without this
/// it runs on any thread, so work a view model started but did not wait for changes its lists while the test reads them.
/// </summary>
internal static class UiThread
{
    public static void Run(Func<Task> test)
    {
        var before = SynchronizationContext.Current;
        var context = new OneThread();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var running = test();
            running.ContinueWith(_ => context.Post(_ => { }, null), TaskScheduler.Default); // Wakes the loop to see the end.
            while (!running.IsCompleted) context.RunNext();
            running.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    /// <summary>What arrives after the test has ended stays in the queue and never runs.</summary>
    private sealed class OneThread : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Call, object? State)> _queue = [];

        public override void Post(SendOrPostCallback call, object? state) => _queue.Add((call, state));

        public void RunNext()
        {
            var (call, state) = _queue.Take();
            call(state);
        }
    }
}
