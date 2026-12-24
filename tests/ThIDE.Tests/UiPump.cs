using System.Collections.Concurrent;

namespace ThIDE.Tests;

/// <summary>
/// A one-thread synchronization context, as the UI thread has: what a view model posts to it runs one
/// after another, never beside the test. xUnit's own context runs posts on any pool thread, so under it a
/// test can see a list half rebuilt (cleared and not yet filled), which no view ever does.
/// </summary>
internal sealed class UiPump : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback, object?)> _queue = new();

    private UiPump() { }

    /// <summary>Runs an async test body, its continuations and everything posted meanwhile on one thread of its own.</summary>
    public static Task RunAsync(Func<Task> body) =>
        Task.Factory.StartNew(() => Run(body), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>The same on the calling thread, which is kept until the body has ended.</summary>
    public static void Run(Func<Task> body)
    {
        var pump = new UiPump();
        var previous = Current;
        SetSynchronizationContext(pump);
        try { pump.RunUntilDone(body()); }
        finally { SetSynchronizationContext(previous); }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        try { _queue.Add((d, state)); }
        catch (InvalidOperationException) { ThreadPool.QueueUserWorkItem(_ => d(state)); }   // after the body finished
    }

    private void RunUntilDone(Task task)
    {
        task.ContinueWith(_ => _queue.CompleteAdding(), TaskScheduler.Default);
        foreach (var (d, state) in _queue.GetConsumingEnumerable()) d(state);
        task.GetAwaiter().GetResult();   // rethrows the body's failure
    }
}
