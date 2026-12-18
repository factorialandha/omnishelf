using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Omnishelf.App.Tests;

/// <summary>
/// Runs an async test body on one thread of its own, as the app's UI thread does: every continuation that
/// comes back with ConfigureAwait(true) runs on that thread, so a view model's plain collections are only
/// ever touched there.
/// </summary>
internal sealed class OneThread : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = [];

    /// <summary>
    /// Work posted after the test body has finished (a background load still unwinding) is dropped: the
    /// thread is gone and the test is over. Adding to a completed queue would crash the test process.
    /// </summary>
    public override void Post(SendOrPostCallback d, object? state)
    {
        try
        {
            queue.Add((d, state));
        }
        catch (InvalidOperationException) when (queue.IsAddingCompleted)
        {
        }
    }

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    public static void Run(Func<Task> body)
    {
        var context = new OneThread();
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            SetSynchronizationContext(context);
            context.Post(async _ =>
            {
                try
                {
                    await body().ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    context.queue.CompleteAdding();
                }
            }, null);
            foreach (var (callback, state) in context.queue.GetConsumingEnumerable())
            {
                callback(state);
            }
        })
        {
            IsBackground = true,
            Name = "Test UI thread",
        };
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
